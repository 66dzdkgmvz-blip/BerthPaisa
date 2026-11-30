// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Debt;

namespace BerthPaisa.Domain.Tests;

public class LoanTests
{
    private static readonly DateOnly Start = new(2026, 7, 1);

    [Theory]
    // Values from standard amortization tables (payment rounded to the nearest cent).
    [InlineData(20000, 0.06, 60, 386.66)]
    [InlineData(300000, 0.065, 360, 1896.20)]
    [InlineData(22000, 0.06, 60, 425.32)]
    [InlineData(10000, 0, 24, 416.67)]
    public void Payment_matches_standard_tables(decimal principal, decimal apr, int months, decimal expected) =>
        Assert.Equal(expected, LoanMath.Payment(principal, apr, months));

    [Theory]
    [InlineData(300000, 0.065, 360)]   // rounded payment slightly low → final payment a little larger
    [InlineData(20000, 0.06, 60)]      // rounded payment slightly high → final payment a little smaller
    [InlineData(10000, 0, 24)]
    public void Final_payment_absorbs_rounding_and_term_is_exact(decimal principal, decimal apr, int months)
    {
        var p = LoanMath.Payment(principal, apr, months);
        var s = LoanMath.Schedule(principal, apr, p, Start, termMonths: months);
        Assert.Equal(months, s.Months);
        Assert.Equal(0m, s.Rows[^1].Balance);
        // A sub-cent rounding difference compounds over the term; the final payment stays within 1% of the regular payment.
        Assert.InRange(s.Rows[^1].Payment, p * 0.99m, p * 1.01m);
        Assert.Equal(principal + s.TotalInterest, s.TotalPaid);
    }

    [Fact]
    public void Schedule_pays_off_exactly_and_interest_sums()
    {
        var p = LoanMath.Payment(20000m, 0.06m, 60);
        var s = LoanMath.Schedule(20000m, 0.06m, p, Start);
        Assert.Equal(60, s.Months);
        Assert.Equal(0m, s.Rows[^1].Balance);
        Assert.Equal(s.Rows.Sum(r => r.Interest), s.TotalInterest);
        Assert.Equal(20000m + s.TotalInterest, s.TotalPaid);
        Assert.Equal(100m, s.Rows[0].Interest);                // 20000 × 0.005
        Assert.Equal(286.66m, s.Rows[0].Principal);
        Assert.InRange(s.TotalInterest, 3199m, 3201m);         // ≈ $3,199.6 for this loan
        Assert.Equal(Start.AddMonths(59), s.PayoffDate);
        Assert.True(s.Rows[^1].Payment <= p);                  // final payment trimmed
    }

    [Fact]
    public void Extra_principal_shortens_term_and_saves_interest()
    {
        var p = LoanMath.Payment(20000m, 0.06m, 60);
        var baseline = LoanMath.Schedule(20000m, 0.06m, p, Start);
        var extra = LoanMath.Schedule(20000m, 0.06m, p, Start, extraMonthly: 100m);
        Assert.True(extra.Months < baseline.Months);
        Assert.True(extra.TotalInterest < baseline.TotalInterest);
        var lump = LoanMath.Schedule(20000m, 0.06m, p, Start, oneTimeExtra: new Dictionary<int, decimal> { [1] = 5000m });
        Assert.Equal(15000m - 286.66m, lump.Rows[0].Balance);
    }

    [Fact]
    public void Payment_below_interest_never_amortizes()
    {
        var s = LoanMath.Schedule(100000m, 0.12m, 900m, Start);   // interest 1000 > 900
        Assert.True(s.PaymentTooLow);
        Assert.Empty(s.Rows);
    }

    [Fact]
    public void Max_principal_is_inverse_of_payment()
    {
        var max = LoanMath.MaxPrincipal(386.66m, 0.06m, 60);
        Assert.InRange(max, 19999m, 20000.5m);
        Assert.Equal(2400m, LoanMath.MaxPrincipal(100m, 0, 24));
    }

    [Fact]
    public void Refinance_comparison_and_break_even()
    {
        var current = LoanMath.Payment(200000m, 0.07m, 360);
        var r = LoanMath.Refinance(200000m, 0.07m, current, 0.06m, 360, 3000m, rollFeesIntoLoan: false, Start);
        Assert.True(r.MonthlySavings > 0);
        Assert.Equal((int)Math.Ceiling(3000m / r.MonthlySavings), r.BreakEvenMonths);
        Assert.True(r.LifetimeCostDifference < 0);              // lower rate, same term → cheaper overall
        var worse = LoanMath.Refinance(200000m, 0.06m, LoanMath.Payment(200000m, 0.06m, 360), 0.065m, 360, 3000m, false, Start);
        Assert.Null(worse.BreakEvenMonths);
    }

    [Fact]
    public void Term_comparison_longer_term_lower_payment_more_interest()
    {
        var t = LoanMath.CompareTerms(30000m, 0.07m, [36, 60, 72], Start);
        Assert.True(t[0].Payment > t[1].Payment && t[1].Payment > t[2].Payment);
        Assert.True(t[0].TotalInterest < t[1].TotalInterest && t[1].TotalInterest < t[2].TotalInterest);
    }

    [Fact]
    public void Affordability_from_dti()
    {
        var a = LoanMath.FromIncome(8000m, 0.36m, 800m, null, 0.065m, 360, 60000m, 400m);
        Assert.Equal(1680m, a.MaxMonthlyPayment);              // 2880 − 800 − 400
        Assert.Equal(a.MaxLoan + 60000m, a.MaxPriceWithDownPayment);
        Assert.Contains(a.Explanation, l => l.Contains("not a loan offer"));
        var capped = LoanMath.FromIncome(8000m, 0.36m, 800m, 1200m, 0.065m, 360, 0, 0);
        Assert.Equal(1200m, capped.MaxMonthlyPayment);
    }

    [Fact]
    public void Ownership_cost_includes_down_payment_and_recurring_costs()
    {
        var c = LoanMath.TotalCostOfOwnership(35000m, 5000m, 1000m, 0.07m, 60, 150m, Start);
        Assert.Equal(31000m, c.LoanAmount);
        Assert.Equal(c.MonthlyPayment + 150m, c.MonthlyTotal);
        Assert.Equal(5000m + 31000m + c.TotalInterest + 150m * 60, c.TotalCostOverTerm);
    }
}

public class CardTests
{
    [Fact]
    public void Utilization_and_interest_estimate()
    {
        Assert.Equal(0.25m, CardMath.Utilization(1250m, 5000m));
        Assert.Equal(0m, CardMath.Utilization(-50m, 5000m));        // credit balance
        Assert.Equal(0m, CardMath.Utilization(100m, null));
        Assert.Equal(20.00m, CardMath.MonthlyInterestEstimate(1000m, 0.24m));
    }

    [Fact]
    public void Minimum_rule_floor_percent_plus_interest_capped_at_balance()
    {
        var rule = new MinimumPaymentRule(25m, 0.01m, true);
        Assert.Equal(25m, rule.For(500m, 10m));                    // 5 + 10 < 25 → floor
        Assert.Equal(80m, rule.For(5000m, 30m));                   // 50 + 30
        Assert.Equal(12m, rule.For(10m, 2m));                      // never more than balance + interest
    }

    [Fact]
    public void Minimum_only_takes_far_longer_and_costs_more_than_fixed()
    {
        var rule = new MinimumPaymentRule();
        var min = CardMath.Simulate(5000m, 0.2299m, null, rule);
        var fixedPay = CardMath.Simulate(5000m, 0.2299m, 250m, null);
        Assert.False(fixedPay.NeverPaysOff);
        Assert.True(min.Months > fixedPay.Months);
        Assert.True(min.TotalInterest > fixedPay.TotalInterest);
        Assert.Equal(fixedPay.TotalPaid, 5000m + fixedPay.TotalInterest);
    }

    [Fact]
    public void Payment_below_interest_is_flagged()
    {
        var r = CardMath.Simulate(10000m, 0.30m, 200m, null);       // interest 250
        Assert.True(r.NeverPaysOff);
        Assert.Null(r.Months);
    }

    [Fact]
    public void Statement_balance_is_distinct_from_current_balance()
    {
        var t = new CreditCardTerms(Guid.NewGuid(), "Bank", "Visa", 0.24m, null, null, null, null, 5, 1, 800m, null, 25m, new MinimumPaymentRule(),
            0, null, RewardKind.Cashback, 0.01m, 1m, []);
        var (pay, why) = CardMath.InterestFreeAmount(t, currentOwed: 1200m);
        Assert.Equal(800m, pay);
        Assert.Contains("statement balance", why);
    }

    [Fact]
    public void Intro_apr_applies_until_end_date()
    {
        var t = new CreditCardTerms(Guid.NewGuid(), null, null, 0.24m, null, null, 0m, new DateOnly(2027, 1, 1), null, null, null, null, null, new MinimumPaymentRule(),
            0, null, RewardKind.None, 0, 1, []);
        Assert.Equal(0m, t.AprOn(new DateOnly(2026, 12, 31)));
        Assert.Equal(0.24m, t.AprOn(new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void Offer_value_uses_category_rates_point_value_credits_and_fee()
    {
        var spend = new Dictionary<string, decimal> { ["Dining"] = 4000m, ["Groceries"] = 6000m, ["Other"] = 10000m };
        var points = new CardMath.OfferInput("Travel card", 95m, RewardKind.Points, 1m, 1.25m, [new RewardRule("Dining", 3m), new RewardRule("Groceries", 2m)], 50m, 600m);
        var v = CardMath.ValueOffer(points, spend);
        // (4000×3 + 6000×2 + 10000×1) × 1.25¢ = 34000 × 0.0125 = 425
        Assert.Equal(425m, v.Rewards);
        Assert.Equal(425m + 50m - 95m, v.NetAnnual);
        Assert.Equal(v.NetAnnual + 600m, v.NetFirstYear);

        var cash = new CardMath.OfferInput("2% card", 0m, RewardKind.Cashback, 0.02m, 1m, [], 0m, 0m);
        Assert.Equal(400m, CardMath.ValueOffer(cash, spend).NetAnnual);
    }
}

public class DebtPlannerTests
{
    private static readonly DebtInput CardA = new(Guid.NewGuid(), "High APR card", 3000m, 0.27m, 90m);
    private static readonly DebtInput CardB = new(Guid.NewGuid(), "Small card", 800m, 0.18m, 25m);
    private static readonly DebtInput Car = new(Guid.NewGuid(), "Car loan", 9000m, 0.06m, 300m);

    [Fact]
    public void Avalanche_pays_less_interest_than_snowball_and_both_finish()
    {
        var av = DebtPlanner.Plan([CardA, CardB, Car], 900m, PayoffStrategy.Avalanche);
        var sn = DebtPlanner.Plan([CardA, CardB, Car], 900m, PayoffStrategy.Snowball);
        Assert.NotNull(av.MonthsToDebtFree);
        Assert.NotNull(sn.MonthsToDebtFree);
        Assert.True(av.TotalInterest <= sn.TotalInterest);
        // Snowball clears the smallest balance first.
        Assert.True(sn.Items.Single(i => i.Id == CardB.Id).PayoffMonth <= sn.Items.Single(i => i.Id == CardA.Id).PayoffMonth);
        // Avalanche clears the highest APR first.
        Assert.True(av.Items.Single(i => i.Id == CardA.Id).PayoffMonth <= av.Items.Single(i => i.Id == Car.Id).PayoffMonth);
    }

    [Fact]
    public void Budget_below_minimums_is_reported()
    {
        var p = DebtPlanner.Plan([CardA, CardB, Car], 300m, PayoffStrategy.Avalanche);
        Assert.True(p.BudgetBelowMinimums);
        Assert.Null(p.MonthsToDebtFree);
    }
}
