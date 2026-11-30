// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Domain.Tests;

public class AccountingTests
{
    private static readonly CashFlowOptions Default = new();

    [Fact]
    public void Card_purchase_counts_once_and_card_payment_is_not_spending()
    {
        var lines = new[]
        {
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -120m),   // purchase on the card
            new FlowLine(TransactionKind.Transfer, null, -120m),                   // checking pays the card
            new FlowLine(TransactionKind.Transfer, null, 120m),                    // card receives payment
        };
        var s = CashFlow.Summarize(lines, Default);
        Assert.Equal(120m, s.GrossSpending);
        Assert.Equal(120m, s.PersonalSpending);
        Assert.Equal(0m, s.Income);
        Assert.Equal(120m, s.TransfersIn);
        Assert.Equal(120m, s.TransfersOut);
    }

    [Fact]
    public void Transfers_between_own_accounts_are_neither_income_nor_spending()
    {
        var s = CashFlow.Summarize([new FlowLine(TransactionKind.Transfer, null, -500m), new FlowLine(TransactionKind.Transfer, null, 500m)], Default);
        Assert.Equal(0m, s.Income);
        Assert.Equal(0m, s.GrossSpending);
        Assert.Equal(0m, s.Net(Default));
    }

    [Fact]
    public void Friends_share_is_excluded_from_personal_spending_and_reimbursement_is_not_income()
    {
        var lines = new[]
        {
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -40m),                                           // my share of dinner
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -60m, SplitOwner.Other, ReimbursementStatus.Expected), // friend's share
            new FlowLine(TransactionKind.Reimbursement, null, 60m),                                                        // friend pays me back
            new FlowLine(TransactionKind.Standard, CategoryKind.Income, 3000m),
        };
        var s = CashFlow.Summarize(lines, Default);
        Assert.Equal(100m, s.GrossSpending);      // the card really was charged $100
        Assert.Equal(40m, s.PersonalSpending);    // but only $40 was my spending
        Assert.Equal(60m, s.OthersShare);
        Assert.Equal(60m, s.ReimbursementsReceived);
        Assert.Equal(3000m, s.Income);            // reimbursement NOT counted as income
        Assert.Equal(2960m, s.Net(Default));
    }

    [Fact]
    public void Reimbursement_can_be_treated_as_income_when_opted_in()
    {
        var opts = new CashFlowOptions(PersonalSpendingExcludesOthersShare: false, ReimbursementsAsIncome: true);
        var s = CashFlow.Summarize([
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -60m, SplitOwner.Other, ReimbursementStatus.Expected),
            new FlowLine(TransactionKind.Reimbursement, null, 60m)], opts);
        Assert.Equal(60m, s.Income);
        Assert.Equal(60m, s.PersonalSpending);
        Assert.Equal(0m, s.Net(opts));
    }

    [Fact]
    public void Forgiven_share_becomes_personal_spending()
    {
        var s = CashFlow.Summarize([new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -25m, SplitOwner.Other, ReimbursementStatus.Forgiven)], Default);
        Assert.Equal(25m, s.PersonalSpending);
        Assert.Equal(0m, s.OthersShare);
    }

    [Fact]
    public void Refunds_reduce_spending_and_uncategorized_inflows_are_income()
    {
        var s = CashFlow.Summarize([
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -200m),
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, 50m),    // refund
            new FlowLine(TransactionKind.Standard, null, -30m),                  // uncategorised purchase
            new FlowLine(TransactionKind.Standard, null, 15m),                   // uncategorised inflow
        ], Default);
        Assert.Equal(180m, s.GrossSpending);
        Assert.Equal(15m, s.Income);
    }

    [Fact]
    public void Adjustments_are_excluded_from_income_and_spending()
    {
        var s = CashFlow.Summarize([new FlowLine(TransactionKind.Adjustment, null, 1000m), new FlowLine(TransactionKind.Adjustment, null, -50m)], Default);
        Assert.Equal(0m, s.Income);
        Assert.Equal(0m, s.GrossSpending);
        Assert.Equal(950m, s.Adjustments);
    }

    [Fact]
    public void Essential_spending_is_tracked_separately()
    {
        var s = CashFlow.Summarize([
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -1500m, IsEssential: true),
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -80m)], Default);
        Assert.Equal(1500m, s.EssentialSpending);
        Assert.Equal(1580m, s.PersonalSpending);
    }

    [Fact]
    public void Aggregated_lines_classify_identically_to_individual_lines()
    {
        var individual = new[]
        {
            new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -10m), new FlowLine(TransactionKind.Standard, CategoryKind.Expense, -15m),
            new FlowLine(TransactionKind.Standard, null, -5m), new FlowLine(TransactionKind.Standard, null, 7m),
        };
        // Aggregation by (kind, category kind, owner, status, essential, sign) — what the store does.
        var aggregated = individual.GroupBy(l => (l.Kind, l.CategoryKind, l.Owner, l.Reimbursement, l.IsEssential, l.Amount > 0))
            .Select(g => g.First() with { Amount = g.Sum(x => x.Amount) });
        Assert.Equal(CashFlow.Summarize(individual, Default), CashFlow.Summarize(aggregated, Default));
    }

    [Fact]
    public void Net_worth_treats_liabilities_as_amounts_owed()
    {
        var checking = Acct(AccountType.Checking);
        var card = Acct(AccountType.CreditCard);
        var mortgage = Acct(AccountType.Mortgage);
        var excluded = Acct(AccountType.Savings) with { IncludeInNetWorth = false };
        var nw = NetWorth.Compute([
            new AccountBalance(checking, 5000m), new AccountBalance(card, -1200m), new AccountBalance(mortgage, -250000m), new AccountBalance(excluded, 999m)]);
        Assert.Equal(5000m, nw.Assets);
        Assert.Equal(251200m, nw.Liabilities);
        Assert.Equal(-246200m, nw.NetWorth);
        Assert.Equal(3, nw.Included.Count);
    }

    [Fact]
    public void Overpaid_card_reduces_liabilities_instead_of_becoming_an_asset()
    {
        var nw = NetWorth.Compute([new AccountBalance(Acct(AccountType.CreditCard), 25m)]);
        Assert.Equal(0m, nw.Assets);
        Assert.Equal(-25m, nw.Liabilities);
        Assert.Equal(25m, nw.NetWorth);
    }

    [Fact]
    public void Reimbursement_allocation_is_fifo_and_never_over_allocates()
    {
        var friend = Guid.NewGuid();
        var s1 = new ReceivableSplit(Guid.NewGuid(), friend, new DateOnly(2026, 1, 5), 30m, ReimbursementStatus.Expected);
        var s2 = new ReceivableSplit(Guid.NewGuid(), friend, new DateOnly(2026, 1, 10), 50m, ReimbursementStatus.Requested);
        var forgiven = new ReceivableSplit(Guid.NewGuid(), friend, new DateOnly(2026, 1, 1), 99m, ReimbursementStatus.Forgiven);
        var r = Guid.NewGuid();
        var (allocs, left) = Receivables.AllocateFifo(r, 100m, [s2, forgiven, s1], []);
        Assert.Equal(2, allocs.Count);
        Assert.Equal(s1.SplitId, allocs[0].SplitId);
        Assert.Equal(30m, allocs[0].Amount);
        Assert.Equal(50m, allocs[1].Amount);
        Assert.Equal(20m, left);

        var balances = Receivables.Balances([s1, s2, forgiven], allocs);
        Assert.Equal(0m, balances.Single().Outstanding);
        Assert.Equal(0, balances.Single().OpenItems);
    }

    [Fact]
    public void Partial_reimbursement_leaves_outstanding_balance()
    {
        var friend = Guid.NewGuid();
        var s1 = new ReceivableSplit(Guid.NewGuid(), friend, new DateOnly(2026, 1, 5), 80m, ReimbursementStatus.Expected);
        var (allocs, left) = Receivables.AllocateFifo(Guid.NewGuid(), 30m, [s1], []);
        Assert.Equal(0m, left);
        var b = Receivables.Balances([s1], allocs).Single();
        Assert.Equal(50m, b.Outstanding);
        // Second payment allocates only the remainder.
        var (more, left2) = Receivables.AllocateFifo(Guid.NewGuid(), 70m, [s1], allocs);
        Assert.Equal(50m, more.Single().Amount);
        Assert.Equal(20m, left2);
    }

    private static Account Acct(AccountType t) => new(Guid.NewGuid(), Guid.NewGuid(), t.ToString(), t, null, null, "USD", 0, new DateOnly(2026, 1, 1));
}

public class TransactionRuleTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly Account Checking = new(Guid.NewGuid(), Profile, "Checking", AccountType.Checking, null, null, "USD", 0, new DateOnly(2026, 1, 1));

    private static Transaction Tx(decimal amount, params Split[] splits) =>
        new(Guid.NewGuid(), Profile, Checking.Id, new DateOnly(2026, 3, 1), amount, "USD", "Store", null, TransactionKind.Standard, TransactionStatus.Cleared,
            splits.Length == 0 ? [new Split(Guid.NewGuid(), null, amount)] : splits);

    [Fact]
    public void Splits_must_sum_to_amount() =>
        Assert.Contains("Split lines must add up exactly to the transaction amount.",
            TransactionRules.Validate(Tx(-100m, new Split(Guid.NewGuid(), null, -60m), new Split(Guid.NewGuid(), null, -30m)), Checking));

    [Fact]
    public void Others_share_requires_a_person_and_must_be_an_outflow()
    {
        var e = TransactionRules.Validate(Tx(-100m, new Split(Guid.NewGuid(), null, -50m), new Split(Guid.NewGuid(), null, -50m, Owner: SplitOwner.Other)), Checking);
        Assert.Contains("Choose who owes the shared portion.", e);
    }

    [Fact]
    public void Sub_cent_amounts_are_rejected() =>
        Assert.Contains("Amounts can have at most two decimal places.", TransactionRules.Validate(Tx(-1.005m), Checking));

    [Fact]
    public void Profile_mismatch_is_rejected()
    {
        var t = Tx(-5m) with { ProfileId = Guid.NewGuid() };
        Assert.Contains("The transaction's profile must match its account's profile.", TransactionRules.Validate(t, Checking));
    }

    [Fact]
    public void Valid_shared_purchase_passes()
    {
        var t = Tx(-100m, new Split(Guid.NewGuid(), null, -40m), new Split(Guid.NewGuid(), null, -60m, Owner: SplitOwner.Other, CounterpartyId: Guid.NewGuid(), Reimbursement: ReimbursementStatus.Expected));
        Assert.Empty(TransactionRules.Validate(t, Checking));
    }

    [Fact]
    public void Transfer_legs_must_be_equal_and_opposite()
    {
        var g = Guid.NewGuid();
        var a = Tx(-100m) with { Kind = TransactionKind.Transfer, TransferGroupId = g };
        var b = Tx(90m) with { Kind = TransactionKind.Transfer, TransferGroupId = g, AccountId = Guid.NewGuid() };
        Assert.Contains("Both sides of a transfer must have equal and opposite amounts.", TransactionRules.ValidateTransfer(a, b));
    }

    [Fact]
    public void Payee_normalisation_ignores_store_numbers_and_punctuation()
    {
        Assert.Equal("STARBUCKS", DuplicateDetection.NormalizePayee("STARBUCKS #1234"));
        Assert.Equal(DuplicateDetection.NormalizePayee("Trader Joe's #552"), DuplicateDetection.NormalizePayee("TRADER JOE S 552"));
    }

    [Fact]
    public void Fingerprint_is_stable_and_sensitive_to_amount()
    {
        var acc = Guid.NewGuid();
        var d = new DateOnly(2026, 2, 3);
        Assert.Equal(DuplicateDetection.Fingerprint(acc, d, -4.5m, "Cafe #1"), DuplicateDetection.Fingerprint(acc, d, -4.50m, "CAFE 2"));
        Assert.NotEqual(DuplicateDetection.Fingerprint(acc, d, -4.5m, "Cafe"), DuplicateDetection.Fingerprint(acc, d, -4.51m, "Cafe"));
    }

    [Fact]
    public void Possible_duplicate_detection_uses_window_and_similarity()
    {
        var d = new DateOnly(2026, 2, 3);
        Assert.True(DuplicateDetection.IsPossibleDuplicate((d, -20m, "NETFLIX.COM"), (d.AddDays(2), -20m, "Netflix")));
        Assert.False(DuplicateDetection.IsPossibleDuplicate((d, -20m, "Netflix"), (d.AddDays(5), -20m, "Netflix")));
        Assert.False(DuplicateDetection.IsPossibleDuplicate((d, -20m, "Netflix"), (d, -20m, "Spotify")));
    }

    [Fact]
    public void Category_suggestion_prefers_recent_and_frequent_use()
    {
        var groceries = Guid.NewGuid();
        var dining = Guid.NewGuid();
        var today = new DateOnly(2026, 6, 1);
        var history = new List<Suggestions.History>
        {
            new("Whole Foods #10", groceries, Guid.Empty, today.AddDays(-3)),
            new("WHOLE FOODS", groceries, Guid.Empty, today.AddDays(-30)),
            new("Whole Foods", dining, Guid.Empty, today.AddDays(-700)),
        };
        var s = Suggestions.SuggestCategory("Whole Foods Market", history, today);
        Assert.NotNull(s);
        Assert.Equal(groceries, s!.CategoryId);
        Assert.True(s.Confidence > 0.7);
        Assert.Null(Suggestions.SuggestCategory("Unknown Shop", history, today));
    }
}
