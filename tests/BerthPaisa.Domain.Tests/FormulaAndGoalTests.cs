// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Formulas;
using BerthPaisa.Domain.Goals;

namespace BerthPaisa.Domain.Tests;

public class FormulaEngineTests
{
    private static decimal? Eval(string f, params (string, decimal)[] vars) =>
        FormulaEngine.Evaluate(f, vars.ToDictionary(v => v.Item1, v => v.Item2)).Value;

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("2 ^ 3 ^ 2", "512")]           // right associative
    [InlineData("-2 ^ 2", "-4")]               // unary minus binds looser than ^
    [InlineData("10 % 4", "2")]
    [InlineData("0.1 + 0.2", "0.3")]           // decimal, no float drift
    [InlineData("min(3, 1, 2) + max(4, 9)", "10")]
    [InlineData("round(2.345, 2)", "2.35")]
    [InlineData("if(3 > 2, 10, 20)", "10")]
    [InlineData("if(1 == 2 or 2 >= 2, 1, 0)", "1")]
    [InlineData("not (1 < 2)", "0")]
    [InlineData("clamp(15, 0, 10)", "10")]
    [InlineData("1_000 × 3 ÷ 2 − 1", "1499")]
    public void Evaluates_expressions(string f, string expected) => Assert.Equal(decimal.Parse(expected), Eval(f));

    [Fact]
    public void Variables_are_case_insensitive_and_missing_ones_are_reported()
    {
        Assert.Equal(3000m, Eval("months * Monthly_Essential", ("MONTHS", 6), ("monthly_essential", 500)));
        var r = FormulaEngine.Evaluate("a + b + c", new Dictionary<string, decimal> { ["a"] = 1 });
        Assert.Null(r.Value);
        Assert.Equal(["b", "c"], r.Missing);
    }

    [Fact]
    public void If_is_lazy_so_untaken_branch_cannot_fail()
    {
        Assert.Equal(1m, Eval("if(x == 0, 1, 10 / x)", ("x", 0)));
    }

    [Theory]
    [InlineData("1 / 0", "divides by zero")]
    [InlineData("2 ^ 0.5", "whole-number exponents")]
    [InlineData("2 ^ 5000", "between")]
    [InlineData("sqrt(-1)", "negative")]
    [InlineData("99999999999999999999999999 * 99999999999", "too large")]
    [InlineData("round(1, 2.5)", "whole number")]
    public void Runtime_errors_are_values_not_crashes(string f, string fragment)
    {
        var r = FormulaEngine.Evaluate(f, new Dictionary<string, decimal>());
        Assert.Null(r.Value);
        Assert.Contains(fragment, r.Error);
    }

    [Theory]
    [InlineData("1 +", "ends unexpectedly")]
    [InlineData("foo(1)", "Unknown function")]
    [InlineData("min()", "takes")]
    [InlineData("(1 + 2", "Missing ')'")]
    [InlineData("1 $ 2", "Unexpected character")]
    [InlineData("System.IO.File.Delete(\"x\")", "Unexpected character")]
    [InlineData("\"text\"", "Unexpected character")]
    [InlineData("a b", "Unexpected 'b'")]
    public void Malformed_or_hostile_input_is_rejected(string f, string fragment)
    {
        var p = FormulaEngine.Parse(f);
        Assert.False(p.Ok);
        Assert.Contains(fragment, p.Error);
    }

    [Fact]
    public void Size_and_depth_limits()
    {
        Assert.Contains("at most", FormulaEngine.Parse(new string('1', 1001)).Error);
        Assert.Contains("nested too deeply", FormulaEngine.Parse(new string('(', 60) + "1" + new string(')', 60)).Error);
        Assert.Contains("too complex", FormulaEngine.Parse(string.Join("+", Enumerable.Repeat("1", 300))).Error);
    }

    [Fact]
    public void Validate_reports_unknown_inputs()
    {
        var problems = FormulaEngine.Validate("months * rent + utilties", new HashSet<string>(["months", "rent", "utilities"], StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["Unknown input: utilties."], problems);
        Assert.Empty(FormulaEngine.Validate("months * rent", new HashSet<string>(["months", "rent"])));
    }

    [Fact]
    public void Finance_functions_match_closed_forms()
    {
        // $10,000 in 24 months at 4%/yr from $0: 10000·r/((1+r)^24 − 1) with r = 0.04/12 → 400.92 (hand-checked).
        var p = Eval("pmt(0.04 / 12, 24, 0, 10000)")!.Value;
        Assert.Equal(400.92m, Math.Round(p, 2));
        // Loan payment: $20,000 at 6% for 60 months → $386.66 (standard amortization table value).
        Assert.Equal(386.66m, Math.Round(Eval("pmt(0.06 / 12, 60, -20000, 0)")!.Value, 2));
        Assert.Equal(1200m, Eval("fv(0, 12, 100, 0)"));
        // fv and pmt are inverses.
        Assert.Equal(10000m, Math.Round(Eval("fv(0.04/12, 24, pmt(0.04/12, 24, 0, 10000), 0)")!.Value, 6));
    }

    [Fact]
    public void Identifier_slugging()
    {
        Assert.Equal("monthly_rent", FormulaEngine.ToIdentifier("Monthly rent"));
        Assert.Equal("_3_month_buffer", FormulaEngine.ToIdentifier("3-month buffer"));
    }

    [Fact]
    public void Cycle_detection_and_topological_order()
    {
        var acyclic = new Dictionary<string, IReadOnlyCollection<string>> { ["c"] = ["b"], ["b"] = ["a"], ["a"] = [] };
        Assert.Null(DependencyGraph.FindCycle(acyclic));
        Assert.Equal(["a", "b", "c"], DependencyGraph.Order(acyclic));
        var cyclic = new Dictionary<string, IReadOnlyCollection<string>> { ["a"] = ["b"], ["b"] = ["c"], ["c"] = ["a"] };
        var cycle = DependencyGraph.FindCycle(cyclic)!;
        Assert.Equal(cycle[0], cycle[^1]);
        Assert.Throws<InvalidOperationException>(() => DependencyGraph.Order(cyclic));
    }
}

public class GoalTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    [Fact]
    public void Emergency_fund_formula_target_and_required_monthly()
    {
        var g = new Goal(Guid.NewGuid(), Guid.NewGuid(), "Emergency fund", GoalKind.EmergencyFund, null, "months * monthly_essential_spending", 1,
            new DateOnly(2027, 6, 30), 1, 500m, null, 0, 0, [new GoalInput("months", "Months of expenses", 6)], []);
        var e = GoalMath.Evaluate(g, 3000m, new Dictionary<string, decimal> { ["monthly_essential_spending"] = 2000m }, Today);
        Assert.Null(e.Error);
        Assert.Equal(12000m, e.Target);
        Assert.Equal(0.25m, e.Progress);
        Assert.Equal(750m, e.RequiredMonthly);        // 9000 over 12 months, no growth
        Assert.Equal(18, e.MonthsToTarget);           // 9000 / 500
    }

    [Fact]
    public void Formula_error_is_reported_not_thrown()
    {
        var g = new Goal(Guid.NewGuid(), Guid.NewGuid(), "Bad", GoalKind.Custom, null, "months * unknown_thing", 1, null, 1, 100, null, 0, 0, [new GoalInput("months", "Months", 3)], []);
        var e = GoalMath.Evaluate(g, 0, new Dictionary<string, decimal>(), Today);
        Assert.Null(e.Target);
        Assert.Contains("unknown_thing", e.Error);
    }

    [Fact]
    public void Months_to_reach_with_growth_and_never()
    {
        Assert.Equal(10, GoalMath.MonthsToReach(0, 1000, 100, 0));
        // Target 1040: 11 months without growth (1100), 10 months at 1%/month (100·(1.01^10−1)/0.01 = 1046.22).
        Assert.Equal(11, GoalMath.MonthsToReach(0, 1040, 100, 0));
        Assert.Equal(10, GoalMath.MonthsToReach(0, 1040, 100, 0.01m));
        Assert.Null(GoalMath.MonthsToReach(0, 1000, 0, 0));
        Assert.Equal(0, GoalMath.MonthsToReach(1000, 1000, 0, 0));
    }

    [Fact]
    public void Allocation_respects_priority_caps_dependencies_and_explains_delays()
    {
        var emergency = new AllocationGoal(Guid.NewGuid(), "Emergency fund", 1, 0, 3000, 0, 0, [], new DateOnly(2026, 12, 31));
        var car = new AllocationGoal(Guid.NewGuid(), "Car", 2, 0, 2000, 500, 0, [], new DateOnly(2026, 10, 31));
        var trip = new AllocationGoal(Guid.NewGuid(), "Trip", 3, 0, 600, 0, 0, [emergency.Id], null);
        var r = GoalAllocator.Simulate([trip, car, emergency], 1000m, Today);

        var e = r.Plans.Single(p => p.GoalId == emergency.Id);
        var c = r.Plans.Single(p => p.GoalId == car.Id);
        var t = r.Plans.Single(p => p.GoalId == trip.Id);
        Assert.Equal(1000m, e.FirstMonthAllocation);   // uncapped top priority takes the whole surplus
        Assert.Equal(0m, c.FirstMonthAllocation);
        Assert.Equal(3, e.CompletionMonthIndex);        // 3000 / 1000
        Assert.Equal(0m, t.FirstMonthAllocation);       // depends on the emergency fund
        Assert.Contains(t.Explanations, x => x.Contains("Starts after Emergency fund"));
        Assert.True(c.MissesTargetDate);
        Assert.Contains(c.Explanations, x => x.Contains("higher-priority goals (Emergency fund)"));
        Assert.True(t.CompletionMonthIndex > e.CompletionMonthIndex);
    }

    [Fact]
    public void Allocation_with_no_surplus_explains_lack_of_progress()
    {
        var g = new AllocationGoal(Guid.NewGuid(), "Savings", 1, 0, 1000, 0, 0, [], null);
        var r = GoalAllocator.Simulate([g], 0m, Today, maxMonths: 24);
        Assert.Null(r.Plans[0].CompletionMonthIndex);
        Assert.Contains(r.Plans[0].Explanations, x => x.Contains("No monthly surplus"));
    }

    [Fact]
    public void Surplus_protects_essentials_and_debt_first()
    {
        var (s, lines) = SurplusCalculator.Compute(5000m, 2500m, 300m, 1200m);
        Assert.Equal(1000m, s);
        Assert.Equal(4, lines.Count);
        var (o, l2) = SurplusCalculator.Compute(5000m, 2500m, 300m, 1200m, userOverride: 800m);
        Assert.Equal(800m, o);
        Assert.Equal(800m, l2.Sum(x => x.Amount));
    }
}
