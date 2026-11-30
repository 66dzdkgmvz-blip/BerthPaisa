// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Application.Debt;

public sealed record LoanTerms(Guid AccountId, string? Lender, decimal OriginalPrincipal, decimal Apr, int TermMonths, DateOnly OriginationDate,
    DateOnly FirstPaymentDate, decimal ScheduledPayment, decimal EscrowMonthly, decimal Fees, string? Notes);

public interface IDebtStore
{
    Task<CreditCardTerms?> CardTermsAsync(Guid accountId);
    Task SaveCardTermsAsync(CreditCardTerms t);
    Task<IReadOnlyList<CardBenefit>> BenefitsAsync(Guid accountId);
    Task SaveBenefitAsync(CardBenefit b);
    Task DeleteBenefitAsync(Guid id);
    Task<IReadOnlyList<CardStatement>> StatementsAsync(Guid accountId);
    Task SaveStatementAsync(CardStatement s);

    Task<LoanTerms?> LoanAsync(Guid accountId);
    Task SaveLoanAsync(LoanTerms l);
}

public sealed record CardOverview(Account Account, decimal Owed, decimal? Limit, decimal Utilization, CreditCardTerms? Terms, decimal PayToAvoidInterest,
    string InterestNote, decimal EstimatedMonthlyInterest, decimal YearToDateSpend, decimal EstimatedRewardsYtd, IReadOnlyList<CardBenefit> Benefits,
    IReadOnlyList<(DateOnly Date, decimal Amount)> Payments)
{
    public decimal Available => Limit is decimal l ? l - Math.Max(0, Owed) : 0;
}

public sealed record LoanOverview(Account Account, LoanTerms? Terms, decimal Owed, decimal PaidOffFraction, AmortizationResult? Remaining, IReadOnlyList<(DateOnly Date, decimal Amount)> Payments);

/// <summary>Credit-card and loan use cases. Never sends payments; only records what the user did and calculates estimates.</summary>
public sealed class DebtService(ILedgerStore ledger, LedgerService ledgerService, IDebtStore store, Func<DateOnly> today)
{
    public IDebtStore Store { get; } = store;

    public async Task<IReadOnlyList<CardOverview>> CardsAsync(ProfileScope scope)
    {
        var t = today();
        var balances = (await ledger.BalancesAsync(scope, t)).Where(b => b.Account.Type == AccountType.CreditCard).ToList();
        var list = new List<CardOverview>();
        foreach (var b in balances)
        {
            var terms = await Store.CardTermsAsync(b.Account.Id);
            var owed = NetWorth.Owed(b.Balance);
            var (payAvoid, note) = terms is null ? (Math.Max(0, owed), "Add the card's terms to see statement and interest details.") : CardMath.InterestFreeAmount(terms, owed);
            var apr = terms?.AprOn(t) ?? 0;
            var interest = terms is null || terms.PaidInFullLastCycle ? 0 : CardMath.MonthlyInterestEstimate(owed, apr);
            var yearStart = new DateOnly(t.Year, 1, 1);
            var flow = CashFlow.Summarize(await ledger.FlowLinesAsync(ProfileScope.Single(b.Account.ProfileId), yearStart, t, [b.Account.Id]), new CashFlowOptions(false));
            var spend = flow.GrossSpending;
            var rewards = terms is null ? 0 : terms.RewardKind switch
            {
                RewardKind.Cashback => MoneyMath.Round(spend * terms.BaseRewardRate),
                RewardKind.Points or RewardKind.Miles => MoneyMath.Round(spend * terms.BaseRewardRate * terms.PointValueCents / 100m),
                _ => 0,
            };
            var payments = (await ledger.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(b.Account.ProfileId), AccountIds = [b.Account.Id], Kinds = [TransactionKind.Transfer], Limit = 24 }))
                .Rows.Where(r => r.Amount > 0).Select(r => (r.Date, r.Amount)).ToList();
            list.Add(new CardOverview(b.Account, owed, b.Account.CreditLimit, CardMath.Utilization(owed, b.Account.CreditLimit), terms, payAvoid, note, interest, spend, rewards,
                await Store.BenefitsAsync(b.Account.Id), payments));
        }
        return list;
    }

    public async Task<IReadOnlyList<LoanOverview>> LoansAsync(ProfileScope scope)
    {
        var t = today();
        var balances = (await ledger.BalancesAsync(scope, t)).Where(b => b.Account.Type.IsLoan()).ToList();
        var list = new List<LoanOverview>();
        foreach (var b in balances)
        {
            var terms = await Store.LoanAsync(b.Account.Id);
            var owed = NetWorth.Owed(b.Balance);
            AmortizationResult? remaining = null;
            if (terms is not null && owed > 0)
            {
                var next = NextPaymentDate(terms, t);
                remaining = LoanMath.Schedule(owed, terms.Apr, terms.ScheduledPayment, next);
            }
            var paid = terms is { OriginalPrincipal: > 0 } ? Math.Clamp(MoneyMath.Round((terms.OriginalPrincipal - owed) / terms.OriginalPrincipal, 4), 0, 1) : 0;
            var payments = (await ledger.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(b.Account.ProfileId), AccountIds = [b.Account.Id], Kinds = [TransactionKind.Transfer], Limit = 24 }))
                .Rows.Where(r => r.Amount > 0).Select(r => (r.Date, r.Amount)).ToList();
            list.Add(new LoanOverview(b.Account, terms, owed, paid, remaining, payments));
        }
        return list;
    }

    public static DateOnly NextPaymentDate(LoanTerms l, DateOnly today)
    {
        var d = l.FirstPaymentDate;
        while (d <= today) d = l.FirstPaymentDate.AddMonths(GoalMonths(l.FirstPaymentDate, d) + 1);
        return d;

        static int GoalMonths(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;
    }

    public static IReadOnlyList<string> Validate(LoanTerms l)
    {
        var e = new List<string>();
        if (l.OriginalPrincipal <= 0) e.Add("Enter the original loan amount.");
        if (l.Apr is < 0 or > 1) e.Add("Enter the APR as a percentage between 0 and 100.");
        if (l.TermMonths is < 1 or > 600) e.Add("The term must be 1–600 months.");
        if (l.ScheduledPayment <= 0) e.Add("Enter the scheduled monthly payment.");
        if (l.FirstPaymentDate < l.OriginationDate) e.Add("The first payment can't be before the loan started.");
        return e;
    }

    public static IReadOnlyList<string> Validate(CreditCardTerms t)
    {
        var e = new List<string>();
        foreach (var (name, v) in new[] { ("Purchase APR", (decimal?)t.PurchaseApr), ("Cash-advance APR", t.CashAdvanceApr), ("Penalty APR", t.PenaltyApr), ("Intro APR", t.IntroApr) })
            if (v is < 0 or > 1) e.Add($"{name} must be between 0% and 100%.");
        if (t.AnnualFee < 0) e.Add("The annual fee can't be negative.");
        if (t.BaseRewardRate < 0 || t.PointValueCents < 0) e.Add("Reward rates can't be negative.");
        if (t.MinimumRule.Percent is < 0 or > 1) e.Add("The minimum-payment percentage must be between 0% and 100%.");
        return e;
    }

    /// <summary>
    /// Records a loan payment as two linked records: a transfer of the principal portion into the loan account (reduces what's owed)
    /// and an interest expense (and optional escrow) from the paying account. Interest defaults to one month at the loan's APR on the current balance.
    /// </summary>
    public async Task<(decimal Principal, decimal Interest, decimal Escrow)> RecordLoanPaymentAsync(Guid loanAccountId, Guid fromAccountId, DateOnly date, decimal total, decimal? interestOverride, decimal escrow)
    {
        var loan = await ledger.AccountAsync(loanAccountId) ?? throw new ValidationException(["The loan account no longer exists."]);
        var terms = await Store.LoanAsync(loanAccountId) ?? throw new ValidationException(["Add the loan's terms first."]);
        var owed = NetWorth.Owed((await ledger.BalancesAsync(ProfileScope.Single(loan.ProfileId), date)).Single(b => b.Account.Id == loanAccountId).Balance);
        var interest = interestOverride ?? MoneyMath.Round(Math.Max(0, owed) * LoanMath.MonthlyRate(terms.Apr));
        var principal = total - interest - escrow;
        if (total <= 0) throw new ValidationException(["Enter the amount paid."]);
        if (principal < 0) throw new ValidationException([$"The payment doesn't cover the {MoneyMath.Format(interest)} of interest{(escrow > 0 ? " and escrow" : "")}. Adjust the interest amount if your statement shows a different figure."]);
        if (principal > owed) throw new ValidationException(["The principal portion is more than what's owed. Check the amount or the loan balance."]);

        var cats = await ledger.CategoriesAsync(ProfileScope.Single(loan.ProfileId));
        var interestCat = cats.FirstOrDefault(c => c.Name == "Loan interest")?.Id ?? cats.FirstOrDefault(c => c.Name == "Debt interest & fees")?.Id;
        if (principal > 0)
            await ledgerService.SaveAsync(new TransactionDraft
            {
                AccountId = fromAccountId, Date = date, Amount = -principal, Kind = TransactionKind.Transfer, TransferAccountId = loanAccountId,
                Payee = $"{loan.Name} payment (principal)", Memo = "Loan payment",
            });
        if (interest > 0)
            await ledgerService.SaveAsync(new TransactionDraft
            {
                AccountId = fromAccountId, Date = date, Amount = -interest, Payee = $"{loan.Name} interest", Memo = "Loan payment",
                Lines = [new SplitDraft(interestCat, -interest)],
            });
        if (escrow > 0)
        {
            var housing = cats.FirstOrDefault(c => c.Name == "Property tax")?.Id ?? cats.FirstOrDefault(c => c.Name == "Housing")?.Id;
            await ledgerService.SaveAsync(new TransactionDraft
            {
                AccountId = fromAccountId, Date = date, Amount = -escrow, Payee = $"{loan.Name} escrow", Memo = "Loan payment (taxes & insurance held in escrow)",
                Lines = [new SplitDraft(housing, -escrow)],
            });
        }
        return (principal, interest, escrow);
    }
}
