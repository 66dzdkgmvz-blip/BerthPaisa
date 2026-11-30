// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;

namespace BerthPaisa.Domain.Tests;

public class RecurrenceTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Monthly_on_31st_clamps_without_drifting()
    {
        var r = new RecurrenceRule(Frequency.Monthly, D(2026, 1, 31));
        Assert.Equal([D(2026, 1, 31), D(2026, 2, 28), D(2026, 3, 31), D(2026, 4, 30)], r.Occurrences(D(2026, 1, 1), D(2026, 4, 30)));
    }

    [Fact]
    public void Leap_year_february()
    {
        var r = new RecurrenceRule(Frequency.Monthly, D(2028, 1, 30));
        Assert.Contains(D(2028, 2, 29), r.Occurrences(D(2028, 2, 1), D(2028, 2, 29)));
    }

    [Fact]
    public void Biweekly_from_a_later_window_stays_on_cadence()
    {
        var r = new RecurrenceRule(Frequency.Biweekly, D(2026, 1, 2));
        var dates = r.Occurrences(D(2026, 3, 1), D(2026, 3, 31)).ToList();
        Assert.All(dates, d => Assert.Equal(0, (d.DayNumber - D(2026, 1, 2).DayNumber) % 14));
        Assert.Equal([D(2026, 3, 13), D(2026, 3, 27)], dates);
    }

    [Fact]
    public void Semi_monthly_first_and_last_day()
    {
        var r = new RecurrenceRule(Frequency.SemiMonthly, D(2026, 2, 15), SecondDay: 0);
        Assert.Equal([D(2026, 2, 15), D(2026, 2, 28), D(2026, 3, 15), D(2026, 3, 31)], r.Occurrences(D(2026, 2, 1), D(2026, 3, 31)));
    }

    [Fact]
    public void End_date_and_once_are_respected()
    {
        Assert.Equal(2, new RecurrenceRule(Frequency.Monthly, D(2026, 1, 5), End: D(2026, 2, 10)).Occurrences(D(2026, 1, 1), D(2026, 12, 31)).Count());
        Assert.Single(new RecurrenceRule(Frequency.Once, D(2026, 5, 5)).Occurrences(D(2026, 1, 1), D(2026, 12, 31)));
        Assert.Empty(new RecurrenceRule(Frequency.Once, D(2026, 5, 5)).Occurrences(D(2026, 6, 1), D(2026, 12, 31)));
    }

    [Fact]
    public void Quarterly_and_yearly()
    {
        Assert.Equal([D(2026, 1, 15), D(2026, 4, 15), D(2026, 7, 15), D(2026, 10, 15)],
            new RecurrenceRule(Frequency.Quarterly, D(2026, 1, 15)).Occurrences(D(2026, 1, 1), D(2026, 12, 31)));
        Assert.Equal([D(2027, 2, 28)], new RecurrenceRule(Frequency.Yearly, D(2024, 2, 29)).Occurrences(D(2027, 1, 1), D(2027, 12, 31)));
    }

    [Fact]
    public void Per_month_normalisation() =>
        Assert.Equal(26m / 12m, new RecurrenceRule(Frequency.Biweekly, D(2026, 1, 1)).PerMonth);
}

public class ReconciliationAndForecastTests
{
    private static readonly Guid Checking = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid Card = Guid.NewGuid();
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 6, 10);

    private static Schedule S(string name, ScheduleKind kind, decimal amount, DateOnly anchor, Frequency f = Frequency.Monthly, Guid? to = null, bool essential = false, bool estimate = false, string? payee = null) =>
        new(Guid.NewGuid(), Profile, name, kind, Checking, to, null, amount, estimate, new RecurrenceRule(f, anchor), essential, Payee: payee);

    [Fact]
    public void Paid_bill_is_matched_and_not_counted_again()
    {
        var rent = S("Rent", ScheduleKind.Bill, 1800m, new DateOnly(2026, 6, 1), essential: true, payee: "Oak Street Apartments");
        var actual = new ActualForMatching(Guid.NewGuid(), Checking, new DateOnly(2026, 6, 2), -1800m, "OAK STREET APTS", TransactionKind.Standard);
        var occ = Reconciliation.Resolve([rent], new(2026, 6, 1), new(2026, 7, 31), Today, [], [actual]);
        Assert.Equal(OccurrenceState.Matched, occ.Single(o => o.DueDate.Month == 6).State);
        Assert.Equal(OccurrenceState.Upcoming, occ.Single(o => o.DueDate.Month == 7).State);

        var f = CashForecast.Project(new Dictionary<Guid, decimal> { [Checking] = 5000m }, occ, Today, 60);
        Assert.Single(f.Events);                         // only July's rent is projected
        Assert.Equal(3200m, f.EndBalance);
    }

    [Fact]
    public void Transaction_matches_at_most_one_occurrence_and_amount_must_match()
    {
        var gym = S("Gym", ScheduleKind.Subscription, 40m, new DateOnly(2026, 6, 1), Frequency.Weekly);
        var actual = new ActualForMatching(Guid.NewGuid(), Checking, new DateOnly(2026, 6, 4), -40m, "Gym", TransactionKind.Standard);
        var occ = Reconciliation.Resolve([gym], new(2026, 6, 1), new(2026, 6, 10), Today, [], [actual]);
        Assert.Equal(1, occ.Count(o => o.State == OccurrenceState.Matched));
        Assert.False(Reconciliation.Matches(gym, new(2026, 6, 1), actual with { Amount = -41m }));
        Assert.True(Reconciliation.Matches(gym with { AmountIsEstimate = true }, new(2026, 6, 1), actual with { Amount = -45m }));
    }

    [Fact]
    public void Skipped_resolution_wins_and_overdue_is_projected_today()
    {
        var phone = S("Phone", ScheduleKind.Bill, 70m, new DateOnly(2026, 6, 5));
        var internet = S("Internet", ScheduleKind.Bill, 60m, new DateOnly(2026, 6, 7));
        var occ = Reconciliation.Resolve([phone, internet], new(2026, 6, 1), new(2026, 6, 30), Today,
            [new OccurrenceResolution(phone.Id, new(2026, 6, 5), OccurrenceState.Skipped, null)], []);
        Assert.Equal(OccurrenceState.Skipped, occ.Single(o => o.Schedule.Id == phone.Id).State);
        Assert.Equal(OccurrenceState.Overdue, occ.Single(o => o.Schedule.Id == internet.Id).State);
        var f = CashForecast.Project(new Dictionary<Guid, decimal> { [Checking] = 100m }, occ, Today, 5);
        Assert.Equal(40m, f.Combined[0].Balance);        // overdue internet applied today
        Assert.Equal(100m, f.StartBalance);
    }

    [Fact]
    public void Transfer_between_pooled_accounts_does_not_change_combined_total()
    {
        var save = S("Save", ScheduleKind.Savings, 500m, new DateOnly(2026, 6, 15), to: Savings);
        var occ = Reconciliation.Resolve([save], Today, Today.AddDays(30), Today, [], []);
        var f = CashForecast.Project(new Dictionary<Guid, decimal> { [Checking] = 1000m, [Savings] = 0m }, occ, Today, 30);
        Assert.Equal(1000m, f.EndBalance);
        Assert.Equal(500m, f.ByAccount[Savings][^1].Balance);
        Assert.Equal(500m, f.ByAccount[Checking][^1].Balance);
    }

    [Fact]
    public void Low_balance_date_is_detected()
    {
        var rent = S("Rent", ScheduleKind.Bill, 1500m, new DateOnly(2026, 6, 20));
        var pay = S("Pay", ScheduleKind.Income, 2000m, new DateOnly(2026, 6, 25));
        var occ = Reconciliation.Resolve([rent, pay], Today, Today.AddDays(30), Today, [], []);
        var f = CashForecast.Project(new Dictionary<Guid, decimal> { [Checking] = 1200m }, occ, Today, 30, lowBalanceThreshold: 100m);
        Assert.Equal(new DateOnly(2026, 6, 20), f.FirstBelowThreshold);
        Assert.Equal(-300m, f.LowestBalance);
        Assert.Equal(1700m, f.EndBalance);
    }

    [Fact]
    public void Safe_to_spend_shows_every_component_and_avoids_double_counting()
    {
        var pay = S("Paycheck", ScheduleKind.Income, 2500m, new DateOnly(2026, 6, 15));
        var rent = S("Rent", ScheduleKind.Bill, 1500m, new DateOnly(2026, 6, 1), essential: true);   // already paid → matched
        var power = S("Electric", ScheduleKind.Bill, 120m, new DateOnly(2026, 6, 20), essential: true, estimate: true);
        var stream = S("Streaming", ScheduleKind.Subscription, 15m, new DateOnly(2026, 6, 22));
        var card = S("Card payment", ScheduleKind.DebtPayment, 300m, new DateOnly(2026, 6, 25), to: Card);
        var toSavings = S("To savings (pooled)", ScheduleKind.Savings, 200m, new DateOnly(2026, 6, 28), to: Savings);
        var rentPaid = new ActualForMatching(Guid.NewGuid(), Checking, new DateOnly(2026, 6, 1), -1500m, null, TransactionKind.Standard);
        var occ = Reconciliation.Resolve([pay, rent, power, stream, card, toSavings], Today, new(2026, 6, 30), Today, [], [rentPaid]);
        // rent's June occurrence was before the window start (today), so it is simply not in the window; resolve again from June 1 to prove matching:
        var occAll = Reconciliation.Resolve([pay, rent, power, stream, card, toSavings], new(2026, 6, 1), new(2026, 6, 30), Today, [], [rentPaid]);
        Assert.Equal(OccurrenceState.Matched, occAll.Single(o => o.Schedule.Id == rent.Id).State);

        var r = SafeToSpendCalculator.Compute(new SafeToSpendInputs(Today, new(2026, 6, 30),
            new Dictionary<Guid, decimal> { [Checking] = 1000m, [Savings] = 3000m }, occAll, MonthlyGoalContributions: 304.38m, Buffer: 100m, RemainingDiscretionaryBudget: null));

        Assert.Equal(4000m, r.CashAvailable);
        Assert.Equal(2500m, r.Lines.Single(l => l.Label == "Expected income").Amount);
        Assert.Equal(-120m, r.Lines.Single(l => l.Label == "Essential bills").Amount);   // rent excluded (paid)
        Assert.Equal(-15m, r.Lines.Single(l => l.Label == "Other bills & subscriptions").Amount);
        Assert.Equal(-300m, r.Lines.Single(l => l.Label == "Debt payments").Amount);
        Assert.Equal(0m, r.Lines.Single(l => l.Label == "Savings contributions").Amount); // savings is in the pool
        Assert.Equal(21, r.Days);
        var goals = r.Lines.Single(l => l.Label == "Goal contributions").Amount;
        Assert.Equal(-210.00m, goals);                    // 304.38 × 21 / 30.4375, rounded
        Assert.Equal(4000m + 2500m - 120m - 15m - 300m - 210m - 100m, r.SafeToSpend);
        Assert.Equal(r.Lines.Sum(l => l.Amount), r.SafeToSpend);
        Assert.Contains(r.Assumptions, a => a.Contains("ignored"));
    }

    [Fact]
    public void Budget_limited_headline_never_exceeds_cash_figure_and_never_negative()
    {
        var r = SafeToSpendCalculator.Compute(new SafeToSpendInputs(Today, Today.AddDays(9), new Dictionary<Guid, decimal> { [Checking] = 500m }, [], 0, 0, 120m));
        Assert.Equal(120m, r.Headline);
        var neg = SafeToSpendCalculator.Compute(new SafeToSpendInputs(Today, Today.AddDays(9), new Dictionary<Guid, decimal> { [Checking] = -50m }, [], 0, 0, null));
        Assert.Equal(0m, neg.Headline);
        Assert.Equal(-50m, neg.SafeToSpend);
    }
}

public class BudgetTests
{
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Dining = Guid.NewGuid();

    [Theory]
    [InlineData(BudgetPeriod.Monthly, "2026-01-01", "2026-06-17", "2026-06-01", "2026-06-30")]
    [InlineData(BudgetPeriod.Quarterly, "2026-01-01", "2026-05-17", "2026-04-01", "2026-06-30")]
    [InlineData(BudgetPeriod.Weekly, "2026-06-01", "2026-06-10", "2026-06-08", "2026-06-14")]
    [InlineData(BudgetPeriod.Biweekly, "2026-06-01", "2026-06-20", "2026-06-15", "2026-06-28")]
    [InlineData(BudgetPeriod.Yearly, "2025-03-01", "2026-06-17", "2026-03-01", "2027-02-28")]
    public void Period_alignment(BudgetPeriod p, string start, string date, string from, string to)
    {
        var (f, t) = BudgetMath.PeriodContaining(p, DateOnly.Parse(start), DateOnly.Parse(date));
        Assert.Equal(DateOnly.Parse(from), f);
        Assert.Equal(DateOnly.Parse(to), t);
    }

    [Fact]
    public void Evaluates_remaining_status_and_pace_projection()
    {
        var b = new Budget(Guid.NewGuid(), Guid.NewGuid(), "Household", BudgetPeriod.Monthly, new(2026, 1, 1), false,
            [new BudgetLine(Groceries, 600m), new BudgetLine(Dining, 200m)]);
        var r = BudgetMath.Evaluate(b, new(2026, 6, 15), new Dictionary<Guid, decimal> { [Groceries] = 250m, [Dining] = 210m });
        var g = r.Lines.Single(l => l.CategoryId == Groceries);
        Assert.Equal(350m, g.Remaining);
        Assert.Equal(BudgetStatus.OnTrack, g.Status);
        Assert.Equal(500m, g.Projected);              // 250 after 15 of 30 days → pace 500
        var d = r.Lines.Single(l => l.CategoryId == Dining);
        Assert.Equal(BudgetStatus.Over, d.Status);
        Assert.Equal(-10m, d.Remaining);
        Assert.Equal(800m, r.TotalLimit);
    }

    [Fact]
    public void Pace_warning_before_threshold()
    {
        var b = new Budget(Guid.NewGuid(), Guid.NewGuid(), "B", BudgetPeriod.Monthly, new(2026, 1, 1), false, [new BudgetLine(Dining, 300m)]);
        var r = BudgetMath.Evaluate(b, new(2026, 6, 6), new Dictionary<Guid, decimal> { [Dining] = 100m });
        Assert.Equal(BudgetStatus.Warning, r.Lines[0].Status);   // 33% used but on pace for 500
    }

    [Fact]
    public void Rollover_carries_previous_period_only()
    {
        var b = new Budget(Guid.NewGuid(), Guid.NewGuid(), "B", BudgetPeriod.Monthly, new(2026, 1, 1), true, [new BudgetLine(Groceries, 500m)]);
        var r = BudgetMath.Evaluate(b, new(2026, 6, 15), new Dictionary<Guid, decimal> { [Groceries] = 100m }, new Dictionary<Guid, decimal> { [Groceries] = 450m });
        Assert.Equal(50m, r.Lines[0].Carried);
        Assert.Equal(550m, r.Lines[0].Available);
        var over = BudgetMath.Evaluate(b, new(2026, 6, 15), new Dictionary<Guid, decimal>(), new Dictionary<Guid, decimal> { [Groceries] = 600m });
        Assert.Equal(-100m, over.Lines[0].Carried);
    }
}
