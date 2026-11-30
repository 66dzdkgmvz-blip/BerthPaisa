// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Formulas;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Debt;

public sealed record AmortizationRow(int Number, DateOnly Date, decimal Payment, decimal Interest, decimal Principal, decimal Extra, decimal Balance);

public sealed record AmortizationResult(IReadOnlyList<AmortizationRow> Rows, decimal TotalInterest, decimal TotalPaid, DateOnly? PayoffDate, bool PaymentTooLow)
{
    public int Months => Rows.Count;
}

/// <summary>
/// Fixed-rate, monthly-payment loan math. Conventions (docs/FINANCIAL_CALCULATIONS.md §Loans):
///  • periodic rate r = APR / 12 (nominal APR, monthly compounding);
///  • each period's interest = round(balance × r, 2), half away from zero; principal = payment − interest;
///  • the final payment is reduced to exactly clear the balance;
///  • extra principal is applied after the scheduled payment in the same period.
/// Lenders may use daily interest accrual or different rounding; results are estimates within cents per period.
/// </summary>
public static class LoanMath
{
    public static decimal MonthlyRate(decimal apr) => apr / 12m;

    /// <summary>
    /// Standard payment for a fully amortizing loan, rounded to the nearest cent (as in published amortization tables).
    /// The schedule's final payment absorbs the rounding difference.
    /// </summary>
    public static decimal Payment(decimal principal, decimal apr, int months)
    {
        if (months <= 0) throw new ArgumentOutOfRangeException(nameof(months));
        if (principal <= 0) return 0;
        return MoneyMath.Round(Finance.Payment(MonthlyRate(apr), months, -principal, 0));
    }

    /// <summary>Largest principal a monthly payment can repay over the term (present value of an annuity).</summary>
    public static decimal MaxPrincipal(decimal payment, decimal apr, int months)
    {
        if (payment <= 0 || months <= 0) return 0;
        var r = MonthlyRate(apr);
        if (r == 0) return MoneyMath.Round(payment * months);
        var g = FormulaEngine.Power(1 + r, months);
        return Math.Floor(payment * (g - 1) / (r * g) * 100m) / 100m;
    }

    /// <param name="termMonths">When known, the payment in this period clears the remaining balance exactly (final-payment adjustment).</param>
    public static AmortizationResult Schedule(decimal balance, decimal apr, decimal payment, DateOnly firstPaymentDate,
        decimal extraMonthly = 0, IReadOnlyDictionary<int, decimal>? oneTimeExtra = null, int maxMonths = 600, int? termMonths = null)
    {
        var r = MonthlyRate(apr);
        var rows = new List<AmortizationRow>();
        decimal totalInterest = 0, totalPaid = 0;
        var b = balance;
        if (b <= 0) return new AmortizationResult(rows, 0, 0, null, false);
        var firstInterest = MoneyMath.Round(b * r);
        if (payment + extraMonthly <= firstInterest)
            return new AmortizationResult(rows, 0, 0, null, true);   // never amortizes

        for (var n = 1; n <= maxMonths && b > 0; n++)
        {
            var interest = MoneyMath.Round(b * r);
            var pay = n == termMonths ? b + interest : Math.Min(payment, b + interest);
            var principal = pay - interest;
            var extra = Math.Min(extraMonthly + (oneTimeExtra?.GetValueOrDefault(n) ?? 0), b - principal);
            if (extra < 0) extra = 0;
            b -= principal + extra;
            totalInterest += interest;
            totalPaid += pay + extra;
            rows.Add(new AmortizationRow(n, firstPaymentDate.AddMonths(n - 1), pay, interest, principal, extra, b));
        }
        return new AmortizationResult(rows, totalInterest, totalPaid, rows.Count > 0 && b <= 0 ? rows[^1].Date : null, false);
    }

    public sealed record RefinanceComparison(
        decimal CurrentPayment, decimal CurrentRemainingInterest, int CurrentMonths,
        decimal NewPayment, decimal NewTotalInterest, int NewMonths, decimal Fees,
        decimal MonthlySavings, decimal LifetimeCostDifference, int? BreakEvenMonths);

    /// <summary>
    /// Compares keeping the current loan with refinancing the current balance (plus fees if rolled in).
    /// Lifetime cost difference = (new interest + fees) − current remaining interest; negative means refinancing costs less overall.
    /// Break-even = months of payment savings needed to recover fees paid upfront.
    /// </summary>
    public static RefinanceComparison Refinance(decimal balance, decimal currentApr, decimal currentPayment, decimal newApr, int newTermMonths, decimal fees, bool rollFeesIntoLoan, DateOnly start)
    {
        var current = Schedule(balance, currentApr, currentPayment, start);
        var newPrincipal = balance + (rollFeesIntoLoan ? fees : 0);
        var newPayment = Payment(newPrincipal, newApr, newTermMonths);
        var refi = Schedule(newPrincipal, newApr, newPayment, start, termMonths: newTermMonths);
        var savings = currentPayment - newPayment;
        var lifetime = refi.TotalInterest + fees - current.TotalInterest;
        int? breakEven = rollFeesIntoLoan ? (savings > 0 ? 0 : null) : savings > 0 ? (int)Math.Ceiling(fees / savings) : null;
        return new RefinanceComparison(currentPayment, current.TotalInterest, current.Months, newPayment, refi.TotalInterest, refi.Months, fees,
            savings, lifetime, breakEven);
    }

    public sealed record TermOption(int Months, decimal Payment, decimal TotalInterest, decimal TotalCost);

    public static IReadOnlyList<TermOption> CompareTerms(decimal principal, decimal apr, IEnumerable<int> terms, DateOnly start) =>
        terms.Select(m =>
        {
            var p = Payment(principal, apr, m);
            var s = Schedule(principal, apr, p, start, termMonths: m);
            return new TermOption(m, p, s.TotalInterest, principal + s.TotalInterest);
        }).ToList();

    public sealed record OwnershipCost(decimal LoanAmount, decimal MonthlyPayment, decimal MonthlyOtherCosts, decimal MonthlyTotal, decimal TotalInterest, decimal TotalCostOverTerm);

    /// <summary>Total cost of ownership over the loan term: price − down payment financed, plus recurring costs (insurance, taxes, maintenance).</summary>
    public static OwnershipCost TotalCostOfOwnership(decimal price, decimal downPayment, decimal fees, decimal apr, int months, decimal monthlyRecurringCosts, DateOnly start)
    {
        var loan = Math.Max(0, price - downPayment + fees);
        var pay = loan > 0 ? Payment(loan, apr, months) : 0;
        var s = Schedule(loan, apr, pay, start, termMonths: months);
        return new OwnershipCost(loan, pay, monthlyRecurringCosts, pay + monthlyRecurringCosts, s.TotalInterest,
            downPayment + s.TotalPaid + monthlyRecurringCosts * months);
    }

    public sealed record Affordability(decimal MaxMonthlyPayment, decimal MaxLoan, decimal MaxPriceWithDownPayment, IReadOnlyList<string> Explanation);

    /// <summary>
    /// Affordability from a debt-to-income limit: max total debt payments = gross monthly income × DTI limit;
    /// available for this loan = that − existing monthly debt payments (and the user's own payment ceiling, if lower).
    /// Lenders apply their own criteria; this is a planning estimate only.
    /// </summary>
    public static Affordability FromIncome(decimal grossMonthlyIncome, decimal dtiLimit, decimal existingMonthlyDebt, decimal? paymentCeiling,
        decimal apr, int months, decimal downPayment, decimal monthlyRecurringCosts)
    {
        var maxDebt = MoneyMath.Round(grossMonthlyIncome * dtiLimit);
        var available = Math.Max(0, maxDebt - existingMonthlyDebt - monthlyRecurringCosts);
        if (paymentCeiling is decimal c) available = Math.Min(available, c);
        var loan = MaxPrincipal(available, apr, months);
        return new Affordability(available, loan, loan + downPayment,
        [
            $"Debt payments limit: {MoneyMath.Format(grossMonthlyIncome)} × {MoneyMath.FormatPercent(dtiLimit, 0)} = {MoneyMath.Format(maxDebt)} per month.",
            $"Minus existing debt payments {MoneyMath.Format(existingMonthlyDebt)} and other monthly costs {MoneyMath.Format(monthlyRecurringCosts)}.",
            paymentCeiling is decimal pc ? $"Capped at your chosen payment of {MoneyMath.Format(pc)}." : "No personal payment cap applied.",
            $"At {MoneyMath.FormatPercent(apr, 2)} APR over {months} months, {MoneyMath.Format(available)}/month repays about {MoneyMath.Format(loan)}.",
            "This is a planning estimate, not a loan offer or approval.",
        ]);
    }
}
