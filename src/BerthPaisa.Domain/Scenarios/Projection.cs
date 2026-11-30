// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Scenarios;

public enum LifeEventKind { IncomeChange, SpendingChange, OneTimeExpense, OneTimeIncome, Purchase, Graduation, Move, Custom }

/// <summary>
/// A change in a plan. Amount meaning by kind:
///  IncomeChange/Graduation — monthly income change (+/−) from Start until End;
///  SpendingChange/Move/Custom — monthly spending change (+/−) from Start until End;
///  OneTimeExpense/OneTimeIncome — a single amount in the Start month;
///  Purchase — price of an asset (car, home) bought in the Start month with DownPayment cash and the rest financed at Apr over TermMonths.
/// </summary>
public sealed record LifeEvent(Guid Id, string Name, LifeEventKind Kind, DateOnly Start, DateOnly? End, decimal Amount,
    decimal DownPayment = 0, decimal Apr = 0, int TermMonths = 0, decimal AssetAnnualChange = 0);

public sealed record ScenarioAssumptions(
    int Years,
    decimal IncomeGrowth,
    decimal Inflation,
    decimal InvestmentReturn,
    decimal CashReturn,
    decimal ShareOfSurplusInvested,
    decimal MinimumCashBuffer);

public sealed record DebtStart(string Name, decimal Balance, decimal Apr, decimal MonthlyPayment);

/// <summary>Starting point captured from real records when the scenario is created (a snapshot; later record changes don't alter it).</summary>
public sealed record ScenarioStart(DateOnly AsOf, decimal Cash, decimal Investments, decimal OtherAssets, IReadOnlyList<DebtStart> Debts, decimal MonthlyIncome, decimal MonthlySpending);

public sealed record ProjectionMonth(DateOnly Month, decimal Income, decimal Spending, decimal DebtPayments, decimal Surplus, decimal Cash, decimal Investments, decimal OtherAssets, decimal Debt)
{
    public decimal NetWorth => Cash + Investments + OtherAssets - Debt;
}

public sealed record ProjectionSummary(decimal EndNetWorth, decimal EndCash, decimal EndInvestments, decimal EndDebt, decimal LowestCash, DateOnly LowestCashMonth,
    DateOnly? FirstShortfall, DateOnly? DebtFree, decimal TotalInterest, decimal AverageMonthlySurplusFirstYear);

public sealed record ProjectionResult(string Variant, IReadOnlyList<ProjectionMonth> Months, ProjectionSummary Summary);

public sealed record VariantSpread(decimal ReturnDelta, decimal IncomeGrowthDelta, decimal InflationDelta)
{
    public static readonly VariantSpread Conservative = new(-0.02m, -0.01m, 0.01m);
    public static readonly VariantSpread Optimistic = new(0.02m, 0.01m, -0.005m);
}

/// <summary>
/// Deterministic monthly projection. Order each month: income and spending (with annual growth applied on each anniversary),
/// event deltas, debt interest and payments, one-time items and purchases, then the surplus is split between investments and cash.
/// Shortfalls draw on cash, then investments; if both are exhausted cash goes negative and the first shortfall is reported.
/// Projections are not predictions: every result is labelled with its assumptions.
/// </summary>
public static class ProjectionEngine
{
    public const string CalcVersion = "projection/1";

    public static ProjectionResult Run(ScenarioStart start, ScenarioAssumptions a, IReadOnlyList<LifeEvent> events, string variant = "Expected", VariantSpread? spread = null)
    {
        var s = spread ?? new VariantSpread(0, 0, 0);
        var ret = a.InvestmentReturn + s.ReturnDelta;
        var growth = a.IncomeGrowth + s.IncomeGrowthDelta;
        var infl = a.Inflation + s.InflationDelta;
        var monthlyInvest = (decimal)(Math.Pow((double)(1 + ret), 1.0 / 12) - 1);
        var monthlyCash = a.CashReturn / 12m;

        var debts = start.Debts.Select(d => new MutableDebt(d.Name, d.Balance, d.Apr, d.MonthlyPayment)).ToList();
        var assets = new List<(decimal Value, decimal MonthlyChange)>();
        decimal cash = start.Cash, inv = start.Investments, other = start.OtherAssets, totalInterest = 0;
        var months = new List<ProjectionMonth>();
        var first = new DateOnly(start.AsOf.Year, start.AsOf.Month, 1).AddMonths(1);
        DateOnly? shortfall = null, debtFree = debts.All(d => d.Balance <= 0) ? start.AsOf : null;
        var lowest = cash;
        var lowestMonth = start.AsOf;
        var horizon = Math.Clamp(a.Years, 1, 60) * 12;

        for (var m = 0; m < horizon; m++)
        {
            var month = first.AddMonths(m);
            var yearsElapsed = m / 12;
            var income = MoneyMath.Round(start.MonthlyIncome * Pow(1 + growth, yearsElapsed));
            var spending = MoneyMath.Round(start.MonthlySpending * Pow(1 + infl, yearsElapsed));
            decimal oneTime = 0;
            foreach (var e in events)
            {
                var active = month >= new DateOnly(e.Start.Year, e.Start.Month, 1) && (e.End is null || month <= e.End.Value);
                var isStartMonth = month.Year == e.Start.Year && month.Month == e.Start.Month;
                switch (e.Kind)
                {
                    case LifeEventKind.IncomeChange or LifeEventKind.Graduation when active: income += e.Amount; break;
                    case LifeEventKind.SpendingChange or LifeEventKind.Move or LifeEventKind.Custom when active: spending += e.Amount; break;
                    case LifeEventKind.OneTimeExpense when isStartMonth: oneTime -= e.Amount; break;
                    case LifeEventKind.OneTimeIncome when isStartMonth: oneTime += e.Amount; break;
                    case LifeEventKind.Purchase when isStartMonth:
                        oneTime -= e.DownPayment;
                        assets.Add((e.Amount, (decimal)(Math.Pow((double)(1 + e.AssetAnnualChange), 1.0 / 12) - 1)));
                        var financed = e.Amount - e.DownPayment;
                        if (financed > 0 && e.TermMonths > 0)
                        {
                            debtFree = null;
                            debts.Add(new MutableDebt(e.Name, financed, e.Apr, LoanMath.Payment(financed, e.Apr, e.TermMonths)));
                        }
                        break;
                }
            }

            decimal debtPayments = 0;
            foreach (var d in debts.Where(d => d.Balance > 0))
            {
                var interest = MoneyMath.Round(d.Balance * d.Apr / 12m);
                var pay = Math.Min(d.Payment, d.Balance + interest);
                d.Balance += interest - pay;
                totalInterest += interest;
                debtPayments += pay;
            }
            if (debtFree is null && debts.All(d => d.Balance <= 0)) debtFree = month;

            for (var i = 0; i < assets.Count; i++) assets[i] = (MoneyMath.Round(assets[i].Value * (1 + assets[i].MonthlyChange)), assets[i].MonthlyChange);
            inv = MoneyMath.Round(inv * (1 + monthlyInvest));
            cash = MoneyMath.Round(cash * (1 + monthlyCash));

            var surplus = income - spending - debtPayments + oneTime;
            if (surplus >= 0)
            {
                var toInvest = cash >= a.MinimumCashBuffer ? MoneyMath.Round(surplus * a.ShareOfSurplusInvested) : 0;
                inv += toInvest;
                cash += surplus - toInvest;
            }
            else
            {
                cash += surplus;
                if (cash < 0 && inv > 0)
                {
                    var draw = Math.Min(inv, -cash);
                    inv -= draw;
                    cash += draw;
                }
                if (cash < 0 && shortfall is null) shortfall = month;
            }
            if (cash < lowest) { lowest = cash; lowestMonth = month; }
            var debtTotal = debts.Sum(d => Math.Max(0, d.Balance));
            months.Add(new ProjectionMonth(month, income, spending, debtPayments, surplus, cash, inv, other + assets.Sum(x => x.Value), debtTotal));
        }

        var last = months[^1];
        var firstYear = months.Take(12).ToList();
        return new ProjectionResult(variant, months, new ProjectionSummary(last.NetWorth, last.Cash, last.Investments, last.Debt, lowest, lowestMonth, shortfall, debtFree,
            totalInterest, MoneyMath.Round(firstYear.Average(x => x.Surplus))));
    }

    public static IReadOnlyList<ProjectionResult> RunVariants(ScenarioStart start, ScenarioAssumptions a, IReadOnlyList<LifeEvent> events) =>
    [
        Run(start, a, events, "Conservative", VariantSpread.Conservative),
        Run(start, a, events, "Expected"),
        Run(start, a, events, "Optimistic", VariantSpread.Optimistic),
    ];

    private static decimal Pow(decimal b, int n) => Formulas.FormulaEngine.Power(b, n);

    private sealed class MutableDebt(string name, decimal balance, decimal apr, decimal payment)
    {
        public string Name { get; } = name;
        public decimal Balance { get; set; } = balance;
        public decimal Apr { get; } = apr;
        public decimal Payment { get; } = payment;
    }

    public static IReadOnlyList<string> Validate(ScenarioAssumptions a, IReadOnlyList<LifeEvent> events)
    {
        var e = new List<string>();
        if (a.Years is < 1 or > 60) e.Add("Choose a horizon between 1 and 60 years.");
        foreach (var (name, v) in new[] { ("Income growth", a.IncomeGrowth), ("Inflation", a.Inflation), ("Investment return", a.InvestmentReturn), ("Cash return", a.CashReturn) })
            if (v is < -0.5m or > 0.5m) e.Add($"{name} should be between −50% and 50% a year.");
        if (a.ShareOfSurplusInvested is < 0 or > 1) e.Add("The share of surplus invested must be between 0% and 100%.");
        foreach (var ev in events)
        {
            if (ev.End is DateOnly end && end < ev.Start) e.Add($"“{ev.Name}” ends before it starts.");
            if (ev.Kind == LifeEventKind.Purchase && (ev.DownPayment < 0 || ev.DownPayment > ev.Amount)) e.Add($"“{ev.Name}”: the down payment must be between 0 and the price.");
            if (ev.Kind == LifeEventKind.Purchase && ev.Amount > ev.DownPayment && ev.TermMonths <= 0) e.Add($"“{ev.Name}”: enter a loan term for the financed amount.");
        }
        return e;
    }
}
