// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Ledger;

/// <summary>
/// One classified line of money movement: a split of a transaction (or an aggregate of identical classification keys).
/// Amount sign is from the account's perspective: negative = money leaving the account (or debt increasing).
/// Classification is linear in Amount, so pre-aggregated lines (GROUP BY the other fields) classify exactly.
/// </summary>
public sealed record FlowLine(
    TransactionKind Kind,
    CategoryKind? CategoryKind,
    decimal Amount,
    SplitOwner Owner = SplitOwner.Self,
    ReimbursementStatus Reimbursement = ReimbursementStatus.None,
    bool IsEssential = false);

public sealed record CashFlowOptions(bool PersonalSpendingExcludesOthersShare = true, bool ReimbursementsAsIncome = false);

public sealed record CashFlowSummary(
    decimal Income,
    decimal GrossSpending,
    decimal PersonalSpending,
    decimal OthersShare,
    decimal EssentialSpending,
    decimal ReimbursementsReceived,
    decimal TransfersIn,
    decimal TransfersOut,
    decimal Adjustments)
{
    /// <summary>
    /// Income minus spending, using the personal or gross spending measure chosen in options.
    /// (Income already contains reimbursements when the workspace treats them as income.)
    /// </summary>
    public decimal Net(CashFlowOptions o) => Income - (o.PersonalSpendingExcludesOthersShare ? PersonalSpending : GrossSpending);

    public decimal SavingsRate(CashFlowOptions o) => Income <= 0 ? 0 : MoneyMath.Round(Net(o) / Income, 4);
}

/// <summary>
/// Accounting conventions (docs/FINANCIAL_CALCULATIONS.md §Accounting):
///  1. Transfers (incl. credit-card and loan payments) are never income or spending. They only move money between the user's accounts.
///     So a card purchase is spending once, when it happens; paying the card later is a transfer.
///  2. Adjustments (opening balances, reconciliations) are never income or spending.
///  3. Reimbursements are not income unless the workspace opts in. They settle receivables created by
///     splits owned by someone else.
///  4. Standard splits: Income-category → income; Expense-category → spending (a positive amount is a refund
///     that reduces spending); uncategorised outflow → spending; uncategorised inflow → income.
///  5. A split owned by another person counts in gross spending but not personal spending (option, default on).
///     If that share is forgiven, it becomes personal spending.
/// </summary>
public static class CashFlow
{
    public static CashFlowSummary Summarize(IEnumerable<FlowLine> lines, CashFlowOptions options)
    {
        decimal income = 0, gross = 0, personal = 0, others = 0, essential = 0, reimb = 0, tIn = 0, tOut = 0, adj = 0;
        foreach (var l in lines)
        {
            switch (l.Kind)
            {
                case TransactionKind.Transfer:
                    if (l.Amount >= 0) tIn += l.Amount; else tOut += -l.Amount;
                    break;
                case TransactionKind.Adjustment:
                    adj += l.Amount;
                    break;
                case TransactionKind.Reimbursement:
                    reimb += l.Amount;
                    if (options.ReimbursementsAsIncome) income += l.Amount;
                    break;
                case TransactionKind.Standard:
                    var isIncome = l.CategoryKind == Ledger.CategoryKind.Income || (l.CategoryKind is null && l.Amount > 0);
                    if (isIncome)
                    {
                        income += l.Amount;
                        break;
                    }
                    var spend = -l.Amount;
                    gross += spend;
                    var othersShare = l.Owner == SplitOwner.Other && l.Reimbursement != ReimbursementStatus.Forgiven;
                    if (othersShare) others += spend;
                    if (!othersShare || !options.PersonalSpendingExcludesOthersShare)
                    {
                        personal += spend;
                        if (l.IsEssential) essential += spend;
                    }
                    break;
            }
        }
        return new CashFlowSummary(income, gross, personal, others, essential, reimb, tIn, tOut, adj);
    }
}

public sealed record AccountBalance(Account Account, decimal Balance);

public sealed record NetWorthSummary(decimal Assets, decimal Liabilities, IReadOnlyList<AccountBalance> Included)
{
    /// <summary>Liabilities are reported as a positive amount owed; net worth = assets − liabilities.</summary>
    public decimal NetWorth => Assets - Liabilities;
}

public static class NetWorth
{
    /// <summary>
    /// Balances use the signed ledger convention: asset accounts are normally positive, liability accounts normally negative
    /// (a card with $500 owed has balance −500). An overpaid card (positive balance) reduces liabilities, it is not an asset.
    /// </summary>
    public static NetWorthSummary Compute(IEnumerable<AccountBalance> balances)
    {
        decimal assets = 0, liabilities = 0;
        var included = new List<AccountBalance>();
        foreach (var b in balances)
        {
            if (!b.Account.IncludeInNetWorth || b.Account.IsArchived) continue;
            included.Add(b);
            if (b.Account.Class == AccountClass.Asset) assets += b.Balance;
            else liabilities += -b.Balance;
        }
        return new NetWorthSummary(assets, liabilities, included);
    }

    /// <summary>Amount owed on a liability account as a positive number (0 if overpaid shows as negative owed).</summary>
    public static decimal Owed(decimal ledgerBalance) => -ledgerBalance;
}

public sealed record ReceivableSplit(Guid SplitId, Guid CounterpartyId, DateOnly Date, decimal OtherShare, ReimbursementStatus Status);

public sealed record ReimbursementAllocation(Guid ReimbursementTransactionId, Guid SplitId, decimal Amount);

public sealed record CounterpartyBalance(Guid CounterpartyId, decimal Owed, decimal Received, int OpenItems)
{
    public decimal Outstanding => Owed - Received;
}

public static class Receivables
{
    /// <summary>Outstanding = others' (non-forgiven) shares − reimbursements allocated to those shares.</summary>
    public static IReadOnlyList<CounterpartyBalance> Balances(IEnumerable<ReceivableSplit> splits, IEnumerable<ReimbursementAllocation> allocations)
    {
        var alloc = allocations.GroupBy(a => a.SplitId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        return splits.Where(s => s.Status != ReimbursementStatus.Forgiven)
            .GroupBy(s => s.CounterpartyId)
            .Select(g =>
            {
                var owed = g.Sum(s => s.OtherShare);
                var received = g.Sum(s => alloc.GetValueOrDefault(s.SplitId));
                var open = g.Count(s => s.OtherShare - alloc.GetValueOrDefault(s.SplitId) > 0);
                return new CounterpartyBalance(g.Key, owed, received, open);
            })
            .OrderByDescending(b => b.Outstanding)
            .ToList();
    }

    /// <summary>
    /// Allocates an incoming reimbursement to the counterparty's open shares, oldest first.
    /// Never allocates more than each share's remaining balance; any excess is returned as unallocated.
    /// </summary>
    public static (IReadOnlyList<ReimbursementAllocation> Allocations, decimal Unallocated) AllocateFifo(
        Guid reimbursementId, decimal amount, IEnumerable<ReceivableSplit> openSplits, IEnumerable<ReimbursementAllocation> existing)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount), "A reimbursement must be a positive amount.");
        var already = existing.GroupBy(a => a.SplitId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        var result = new List<ReimbursementAllocation>();
        var left = amount;
        foreach (var s in openSplits.Where(s => s.Status is not (ReimbursementStatus.Forgiven or ReimbursementStatus.Settled)).OrderBy(s => s.Date).ThenBy(s => s.SplitId))
        {
            if (left <= 0) break;
            var remaining = s.OtherShare - already.GetValueOrDefault(s.SplitId);
            if (remaining <= 0) continue;
            var take = Math.Min(remaining, left);
            result.Add(new ReimbursementAllocation(reimbursementId, s.SplitId, take));
            left -= take;
        }
        return (result, left);
    }
}
