// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Debt;

public enum RewardKind { None, Cashback, Points, Miles }

/// <summary>Minimum payment rule: max(floor, percent × balance + interest-if-included), never more than the balance.</summary>
public sealed record MinimumPaymentRule(decimal Floor = 25m, decimal Percent = 0.01m, bool PlusInterest = true)
{
    public decimal For(decimal balance, decimal monthlyInterest)
    {
        if (balance <= 0) return 0;
        var m = Math.Max(Floor, MoneyMath.Round(balance * Percent + (PlusInterest ? monthlyInterest : 0)));
        return Math.Min(m, balance + monthlyInterest);
    }
}

public sealed record RewardRule(string Category, decimal Rate);

/// <summary>Card terms. Balances live in the ledger; these are the card-specific facts the user enters.</summary>
public sealed record CreditCardTerms(
    Guid AccountId,
    string? Issuer,
    string? Network,
    decimal PurchaseApr,
    decimal? CashAdvanceApr,
    decimal? PenaltyApr,
    decimal? IntroApr,
    DateOnly? IntroAprEnds,
    int? StatementClosingDay,
    int? PaymentDueDay,
    decimal? StatementBalance,
    DateOnly? StatementDate,
    decimal? MinimumPaymentDue,
    MinimumPaymentRule MinimumRule,
    decimal AnnualFee,
    int? AnnualFeeMonth,
    RewardKind RewardKind,
    decimal BaseRewardRate,
    decimal PointValueCents,
    IReadOnlyList<RewardRule> RewardRules,
    bool PaidInFullLastCycle = true,
    string? Notes = null)
{
    /// <summary>APR in effect on <paramref name="date"/> (intro APR until it ends).</summary>
    public decimal AprOn(DateOnly date) => IntroApr is decimal i && IntroAprEnds is DateOnly e && date < e ? i : PurchaseApr;
}

public sealed record CardBenefit(Guid Id, Guid AccountId, string Name, decimal AnnualValue, decimal UsedThisYear, bool IsEstimate = true);

public sealed record CardStatement(Guid Id, Guid AccountId, DateOnly ClosingDate, DateOnly DueDate, decimal StatementBalance, decimal MinimumDue, decimal InterestCharged, decimal FeesCharged);

public sealed record PayoffMonth(int Month, decimal Payment, decimal Interest, decimal Balance);

public sealed record PayoffResult(int? Months, decimal TotalInterest, decimal TotalPaid, IReadOnlyList<PayoffMonth> Schedule, bool NeverPaysOff, string Method);

/// <summary>
/// Credit-card math. Interest is estimated monthly as balance × APR/12. Real issuers accrue daily on the average daily
/// balance and may compound daily, so actual interest typically differs slightly — results are labelled as estimates.
/// Grace period: if the previous statement was paid in full, new purchases do not accrue interest before the due date;
/// paying the statement balance (not the current balance) in full by the due date avoids purchase interest.
/// </summary>
public static class CardMath
{
    public static decimal Utilization(decimal owed, decimal? limit) => limit is > 0 ? MoneyMath.Round(Math.Max(0, owed) / limit.Value, 4) : 0;

    public static decimal MonthlyInterestEstimate(decimal balance, decimal apr) => balance <= 0 ? 0 : MoneyMath.Round(balance * apr / 12m);

    /// <summary>What to pay this cycle to avoid purchase interest (statement balance), distinct from the current balance owed.</summary>
    public static (decimal PayToAvoidInterest, string Explanation) InterestFreeAmount(CreditCardTerms t, decimal currentOwed)
    {
        if (t.StatementBalance is not decimal sb)
            return (currentOwed, "No statement balance entered, so the current balance is shown. Paying the statement balance in full by the due date usually avoids purchase interest.");
        return (Math.Max(0, sb), t.PaidInFullLastCycle
            ? "Pay the statement balance in full by the due date to keep the grace period. Purchases made after the statement date aren't due yet."
            : "Last cycle wasn't paid in full, so interest may already be accruing on new purchases until the balance is fully repaid.");
    }

    public static PayoffResult Simulate(decimal balance, decimal apr, decimal? fixedPayment, MinimumPaymentRule? minimumRule, decimal newPurchasesPerMonth = 0, int maxMonths = 600)
    {
        var schedule = new List<PayoffMonth>();
        decimal totalInterest = 0, totalPaid = 0;
        var b = balance;
        var method = fixedPayment is decimal fp ? $"Fixed {MoneyMath.Format(fp)}/month" : "Minimum payment only";
        for (var m = 1; m <= maxMonths && b > 0; m++)
        {
            var interest = MonthlyInterestEstimate(b, apr);
            var due = fixedPayment ?? minimumRule?.For(b, interest) ?? interest;
            var pay = Math.Min(due, b + interest);
            if (pay <= interest && newPurchasesPerMonth >= 0 && m == 1)
                return new PayoffResult(null, 0, 0, [], true, method);
            b = b + interest - pay + newPurchasesPerMonth;
            totalInterest += interest;
            totalPaid += pay;
            schedule.Add(new PayoffMonth(m, pay, interest, Math.Max(0, b)));
            if (m == maxMonths && b > 0) return new PayoffResult(null, totalInterest, totalPaid, schedule, true, method);
        }
        return new PayoffResult(schedule.Count, totalInterest, totalPaid, schedule, false, method);
    }

    public sealed record OfferInput(string Name, decimal AnnualFee, RewardKind Kind, decimal BaseRate, decimal PointValueCents, IReadOnlyList<RewardRule> Rules, decimal AnnualCreditsValue, decimal FirstYearBonusValue);

    public sealed record OfferValue(string Name, decimal Rewards, decimal Credits, decimal AnnualFee, decimal NetAnnual, decimal NetFirstYear, IReadOnlyList<string> Lines);

    /// <summary>
    /// Estimated yearly value of a card for a user-entered spending profile (category → annual spend):
    /// rewards = Σ spend × rate (rate in "points per dollar" or cash-back fraction) × point value; net = rewards + credits − fee.
    /// All values are estimates based on the user's own assumptions; issuers' terms and caps are not modelled.
    /// </summary>
    public static OfferValue ValueOffer(OfferInput o, IReadOnlyDictionary<string, decimal> annualSpendByCategory)
    {
        var lines = new List<string>();
        decimal rewards = 0;
        foreach (var (cat, spend) in annualSpendByCategory)
        {
            var rate = o.Rules.FirstOrDefault(r => string.Equals(r.Category, cat, StringComparison.OrdinalIgnoreCase))?.Rate ?? o.BaseRate;
            var value = o.Kind == RewardKind.Cashback ? spend * rate : spend * rate * o.PointValueCents / 100m;
            rewards += value;
            if (spend > 0) lines.Add($"{cat}: {MoneyMath.Format(spend, whole: true)} × {(o.Kind == RewardKind.Cashback ? MoneyMath.FormatPercent(rate, 1) : $"{rate:0.##}x @ {o.PointValueCents:0.##}¢")} ≈ {MoneyMath.Format(value)}");
        }
        rewards = MoneyMath.Round(rewards);
        var net = rewards + o.AnnualCreditsValue - o.AnnualFee;
        return new OfferValue(o.Name, rewards, o.AnnualCreditsValue, o.AnnualFee, net, net + o.FirstYearBonusValue, lines);
    }
}

public enum PayoffStrategy { Avalanche, Snowball, Custom }

public sealed record DebtInput(Guid Id, string Name, decimal Balance, decimal Apr, decimal MinimumPayment, int CustomOrder = 0);

public sealed record DebtPlanItem(Guid Id, string Name, int? PayoffMonth, decimal InterestPaid);

public sealed record DebtPlan(PayoffStrategy Strategy, decimal MonthlyBudget, int? MonthsToDebtFree, decimal TotalInterest, IReadOnlyList<DebtPlanItem> Items, bool BudgetBelowMinimums, IReadOnlyList<(int Month, decimal TotalBalance)> Timeline);

/// <summary>
/// Multi-debt payoff with a fixed monthly budget: every debt gets its minimum; the remainder goes to the target debt
/// (avalanche = highest APR, snowball = smallest balance, custom = user order). Paid-off minimums roll into the next target.
/// </summary>
public static class DebtPlanner
{
    public static DebtPlan Plan(IReadOnlyList<DebtInput> debts, decimal monthlyBudget, PayoffStrategy strategy, int maxMonths = 600)
    {
        var minTotal = debts.Sum(d => Math.Min(d.MinimumPayment, d.Balance));
        if (monthlyBudget < minTotal)
            return new DebtPlan(strategy, monthlyBudget, null, 0, debts.Select(d => new DebtPlanItem(d.Id, d.Name, null, 0)).ToList(), true, []);

        var bal = debts.ToDictionary(d => d.Id, d => d.Balance);
        var interest = debts.ToDictionary(d => d.Id, _ => 0m);
        var paidOff = new Dictionary<Guid, int>();
        var timeline = new List<(int, decimal)>();
        IEnumerable<DebtInput> Order() => strategy switch
        {
            PayoffStrategy.Avalanche => debts.OrderByDescending(d => d.Apr).ThenBy(d => bal[d.Id]),
            PayoffStrategy.Snowball => debts.OrderBy(d => bal[d.Id]).ThenByDescending(d => d.Apr),
            _ => debts.OrderBy(d => d.CustomOrder),
        };

        for (var m = 1; m <= maxMonths && bal.Values.Any(v => v > 0); m++)
        {
            foreach (var d in debts.Where(d => bal[d.Id] > 0))
            {
                var i = MoneyMath.Round(bal[d.Id] * d.Apr / 12m);
                bal[d.Id] += i;
                interest[d.Id] += i;
            }
            var left = monthlyBudget;
            foreach (var d in debts.Where(d => bal[d.Id] > 0))
            {
                var p = Math.Min(d.MinimumPayment, bal[d.Id]);
                bal[d.Id] -= p;
                left -= p;
            }
            foreach (var d in Order().Where(d => bal[d.Id] > 0))
            {
                if (left <= 0) break;
                var p = Math.Min(left, bal[d.Id]);
                bal[d.Id] -= p;
                left -= p;
            }
            foreach (var d in debts.Where(d => bal[d.Id] <= 0 && !paidOff.ContainsKey(d.Id))) paidOff[d.Id] = m;
            timeline.Add((m, bal.Values.Sum()));
            if (m == 1 && bal.Values.Sum() >= debts.Sum(d => d.Balance) && debts.Any(d => d.Balance > 0))
            {
                // Budget covers no principal at all: interest ≥ payments.
                return new DebtPlan(strategy, monthlyBudget, null, 0, debts.Select(d => new DebtPlanItem(d.Id, d.Name, null, 0)).ToList(), true, timeline);
            }
        }
        var done = bal.Values.All(v => v <= 0);
        return new DebtPlan(strategy, monthlyBudget, done ? timeline.Count : null, interest.Values.Sum(),
            debts.Select(d => new DebtPlanItem(d.Id, d.Name, paidOff.TryGetValue(d.Id, out var pm) ? pm : null, interest[d.Id])).ToList(), false, timeline);
    }
}
