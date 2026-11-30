// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Scenarios;

namespace BerthPaisa.Domain.Tests;

public class ProjectionTests
{
    private static readonly ScenarioStart Start = new(new DateOnly(2026, 6, 15), 10000m, 20000m, 0m, [], 6000m, 4500m);
    private static readonly ScenarioAssumptions Flat = new(Years: 2, IncomeGrowth: 0, Inflation: 0, InvestmentReturn: 0, CashReturn: 0, ShareOfSurplusInvested: 0.5m, MinimumCashBuffer: 0);

    [Fact]
    public void Flat_assumptions_accumulate_surplus_exactly()
    {
        var r = ProjectionEngine.Run(Start, Flat, []);
        Assert.Equal(24, r.Months.Count);
        Assert.Equal(new DateOnly(2026, 7, 1), r.Months[0].Month);
        Assert.All(r.Months, m => Assert.Equal(1500m, m.Surplus));
        Assert.Equal(10000m + 24 * 750m, r.Summary.EndCash);
        Assert.Equal(20000m + 24 * 750m, r.Summary.EndInvestments);
        Assert.Equal(30000m + 24 * 1500m, r.Summary.EndNetWorth);
        Assert.Null(r.Summary.FirstShortfall);
    }

    [Fact]
    public void Deterministic_for_same_inputs()
    {
        var a = Flat with { InvestmentReturn = 0.07m, IncomeGrowth = 0.03m, Inflation = 0.025m, Years = 10 };
        var r1 = ProjectionEngine.Run(Start, a, []);
        var r2 = ProjectionEngine.Run(Start, a, []);
        Assert.Equal(r1.Summary, r2.Summary);
    }

    [Fact]
    public void Income_growth_applies_on_anniversary()
    {
        var r = ProjectionEngine.Run(Start, Flat with { IncomeGrowth = 0.10m }, []);
        Assert.Equal(6000m, r.Months[11].Income);
        Assert.Equal(6600m, r.Months[12].Income);
    }

    [Fact]
    public void Events_change_income_spending_and_one_time_items()
    {
        var events = new[]
        {
            new LifeEvent(Guid.NewGuid(), "Raise", LifeEventKind.IncomeChange, new(2026, 9, 1), null, 500m),
            new LifeEvent(Guid.NewGuid(), "Move", LifeEventKind.Move, new(2027, 1, 1), new(2027, 6, 30), 300m),
            new LifeEvent(Guid.NewGuid(), "Wedding", LifeEventKind.OneTimeExpense, new(2026, 12, 1), null, 8000m),
        };
        var r = ProjectionEngine.Run(Start, Flat, events);
        Assert.Equal(6000m, r.Months.Single(m => m.Month == new DateOnly(2026, 8, 1)).Income);
        Assert.Equal(6500m, r.Months.Single(m => m.Month == new DateOnly(2026, 9, 1)).Income);
        Assert.Equal(4800m, r.Months.Single(m => m.Month == new DateOnly(2027, 3, 1)).Spending);
        Assert.Equal(4500m, r.Months.Single(m => m.Month == new DateOnly(2027, 7, 1)).Spending);
        Assert.Equal(2000m - 8000m, r.Months.Single(m => m.Month == new DateOnly(2026, 12, 1)).Surplus);
    }

    [Fact]
    public void Purchase_creates_amortizing_loan_and_asset()
    {
        var car = new LifeEvent(Guid.NewGuid(), "New car", LifeEventKind.Purchase, new(2026, 8, 1), null, 30000m, DownPayment: 5000m, Apr: 0.06m, TermMonths: 60);
        var r = ProjectionEngine.Run(Start, Flat with { Years = 6 }, [car]);
        var aug = r.Months.Single(m => m.Month == new DateOnly(2026, 8, 1));
        Assert.Equal(30000m, aug.OtherAssets);
        Assert.True(aug.Debt is > 24000m and < 25000m);
        Assert.Equal(483.32m, aug.DebtPayments);              // payment on 25,000 at 6% for 60 months
        Assert.NotNull(r.Summary.DebtFree);
        Assert.Equal(0m, r.Summary.EndDebt);
        Assert.True(r.Summary.TotalInterest > 3900m);
    }

    [Fact]
    public void Shortfall_draws_cash_then_investments_then_is_flagged()
    {
        var tight = Start with { Cash = 1000m, Investments = 2000m, MonthlySpending = 7000m };   // −1000 per month
        var r = ProjectionEngine.Run(tight, Flat, []);
        Assert.Equal(0m, r.Months[1].Cash);
        Assert.Equal(1000m, r.Months[1].Investments);
        Assert.Equal(new DateOnly(2026, 10, 1), r.Summary.FirstShortfall);
        Assert.True(r.Summary.LowestCash < 0);
    }

    [Fact]
    public void Variants_are_ordered_and_labelled()
    {
        var a = Flat with { InvestmentReturn = 0.06m, IncomeGrowth = 0.02m, Inflation = 0.03m, Years = 10 };
        var v = ProjectionEngine.RunVariants(Start, a, []);
        Assert.Equal(["Conservative", "Expected", "Optimistic"], v.Select(x => x.Variant));
        Assert.True(v[0].Summary.EndNetWorth < v[1].Summary.EndNetWorth);
        Assert.True(v[1].Summary.EndNetWorth < v[2].Summary.EndNetWorth);
    }

    [Fact]
    public void Validation()
    {
        Assert.Contains(ProjectionEngine.Validate(Flat with { Years = 0 }, []), e => e.Contains("horizon"));
        Assert.Contains(ProjectionEngine.Validate(Flat, [new LifeEvent(Guid.NewGuid(), "X", LifeEventKind.Purchase, new(2026, 1, 1), null, 100m, DownPayment: 200m)]), e => e.Contains("down payment"));
    }
}
