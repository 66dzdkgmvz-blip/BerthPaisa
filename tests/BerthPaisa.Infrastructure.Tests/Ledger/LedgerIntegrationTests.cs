// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Infrastructure.Tests.Ledger;

public class LedgerIntegrationTests
{
    private static readonly CashFlowOptions Opts = new();
    private static readonly DateOnly June1 = new(2026, 6, 1);
    private static readonly DateOnly June30 = new(2026, 6, 30);

    [Fact]
    public async Task Primary_profile_gets_default_categories_once()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var p1 = await f.Ledger.EnsurePrimaryProfileAsync();
        var p2 = await f.Ledger.EnsurePrimaryProfileAsync();
        Assert.Equal(p1.Id, p2.Id);
        var cats = await f.Store.CategoriesAsync(ProfileScope.Single(p1.Id));
        Assert.Contains(cats, c => c.Name == "Groceries" && c.IsEssential);
        Assert.Contains(cats, c => c.Name == "Salary & wages" && c.Kind == CategoryKind.Income);
        Assert.Contains(cats, c => c.Name == "Rent" && c.ParentId is not null);
    }

    [Fact]
    public async Task Balances_net_worth_and_cash_flow_from_real_records()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var salary = await f.CategoryIdAsync(me.Id, "Salary & wages");
        var groceries = await f.CategoryIdAsync(me.Id, "Groceries");

        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 1), Amount = 3000m, Payee = "Employer", Lines = [new(salary, 3000m)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 6, 3), Amount = -150m, Payee = "Market", Lines = [new(groceries, -150m)] });
        // Pay the card from checking: a transfer, not spending.
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 20), Amount = -150m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });

        var balances = await f.Store.BalancesAsync(ProfileScope.Single(me.Id), LedgerFixture.Today.AddDays(30));
        Assert.Equal(2000m + 3000m - 150m, balances.Single(b => b.Account.Id == checking.Id).Balance);
        Assert.Equal(0m, balances.Single(b => b.Account.Id == card.Id).Balance);

        var flow = await f.Ledger.CashFlowAsync(ProfileScope.Single(me.Id), June1, June30, Opts);
        Assert.Equal(3000m, flow.Income);
        Assert.Equal(150m, flow.PersonalSpending);   // the card payment did NOT add a second $150
        Assert.Equal(150m, flow.TransfersOut);

        var nw = await f.Ledger.NetWorthAsync(ProfileScope.Single(me.Id), new DateOnly(2026, 7, 1));
        Assert.Equal(4850m, nw.NetWorth);
    }

    [Fact]
    public async Task Balance_as_of_date_excludes_later_transactions()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 10), Amount = -100m });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 20), Amount = -50m });
        var b = await f.Store.BalancesAsync(ProfileScope.Single(me.Id), new DateOnly(2026, 6, 15));
        Assert.Equal(1900m, b.Single(x => x.Account.Id == checking.Id).Balance);
    }

    [Fact]
    public async Task Editing_one_transfer_leg_keeps_both_legs_consistent_and_delete_removes_both()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var legs = await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 5), Amount = -200m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });
        var from = legs[0];
        await f.Ledger.SaveAsync(new TransactionDraft { Id = from.Id, AccountId = checking.Id, Date = new(2026, 6, 6), Amount = -250m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });

        var group = await f.Store.TransferGroupAsync(from.TransferGroupId!.Value);
        Assert.Equal(2, group.Count);
        Assert.Equal(-250m, group.Single(t => t.AccountId == checking.Id).Amount);
        Assert.Equal(250m, group.Single(t => t.AccountId == card.Id).Amount);
        Assert.All(group, t => Assert.Equal(new DateOnly(2026, 6, 6), t.Date));

        var deleted = await f.Ledger.DeleteAsync([from.Id]);
        Assert.Equal(2, deleted.Count);
        Assert.Empty(await f.Store.TransferGroupAsync(from.TransferGroupId!.Value));

        await f.Ledger.UndoDeleteAsync(deleted);
        Assert.Equal(2, (await f.Store.TransferGroupAsync(from.TransferGroupId!.Value)).Count);
    }

    [Fact]
    public async Task Transfers_between_profiles_are_refused()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var theirs = await f.Ledger.CreateAccountAsync(partner.Id, "Partner checking", AccountType.Checking, 0m, new DateOnly(2026, 1, 1));
        var ex = await Assert.ThrowsAsync<ValidationException>(() => f.Ledger.SaveAsync(new TransactionDraft
            { AccountId = checking.Id, Date = June1, Amount = -10m, Kind = TransactionKind.Transfer, TransferAccountId = theirs.Id }));
        Assert.Contains("same profile", ex.Message);
    }

    [Fact]
    public async Task Profiles_are_isolated_in_every_read_path()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var theirs = await f.Ledger.CreateAccountAsync(partner.Id, "Partner checking", AccountType.Checking, 777m, new DateOnly(2026, 1, 1));
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = June1, Amount = -12m, Payee = "My coffee" });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = theirs.Id, Date = June1, Amount = -99m, Payee = "Partner secret purchase" });

        var mine = ProfileScope.Single(me.Id);
        var page = await f.Store.QueryAsync(new TransactionQuery { Scope = mine });
        Assert.All(page.Rows, r => Assert.Equal(me.Id, r.ProfileId));
        Assert.DoesNotContain(page.Rows, r => r.Payee == "Partner secret purchase");
        Assert.Empty((await f.Store.QueryAsync(new TransactionQuery { Scope = mine, Text = "secret" })).Rows);
        Assert.DoesNotContain(await f.Store.AccountsAsync(mine), a => a.Id == theirs.Id);
        Assert.DoesNotContain(await f.Store.BalancesAsync(mine, LedgerFixture.Today), b => b.Account.Id == theirs.Id);
        Assert.Equal(12m, (await f.Ledger.CashFlowAsync(mine, June1, June30, Opts)).GrossSpending);
        Assert.Equal(2000m - 12m, (await f.Ledger.NetWorthAsync(mine)).NetWorth);

        // Unified overview sees both, with attribution.
        var all = ProfileScope.All([me.Id, partner.Id]);
        var both = await f.Store.QueryAsync(new TransactionQuery { Scope = all });
        Assert.Equal(2, both.TotalCount);
        Assert.Contains(both.Rows, r => r.ProfileId == partner.Id);
    }

    [Fact]
    public async Task Categories_from_another_profile_cannot_be_used()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var theirCat = await f.CategoryIdAsync(partner.Id, "Groceries");
        await Assert.ThrowsAsync<ValidationException>(() => f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = June1, Amount = -5m, Lines = [new(theirCat, -5m)] }));
    }

    [Fact]
    public async Task Shared_card_purchase_reimbursement_flow_end_to_end()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var dining = await f.CategoryIdAsync(me.Id, "Dining out");
        var priya = await f.Ledger.GetOrCreateCounterpartyAsync(me.Id, "Priya");

        // $100 dinner on MY card; $60 is Priya's share.
        await f.Ledger.SaveAsync(new TransactionDraft
        {
            AccountId = card.Id, Date = new(2026, 6, 2), Amount = -100m, Payee = "Bistro",
            Lines = [new(dining, -40m), new(dining, -60m, Owner: SplitOwner.Other, CounterpartyId: priya.Id)],
        });

        var scope = ProfileScope.Single(me.Id);
        var balances = await f.Store.BalancesAsync(scope, LedgerFixture.Today);
        Assert.Equal(-100m, balances.Single(b => b.Account.Id == card.Id).Balance);   // the real card liability is $100

        var flow = await f.Ledger.CashFlowAsync(scope, June1, June30, Opts);
        Assert.Equal(100m, flow.GrossSpending);
        Assert.Equal(40m, flow.PersonalSpending);
        var byCat = await f.Store.SpendingByCategoryAsync(scope, June1, June30, personalOnly: true);
        Assert.Equal(40m, byCat.Single(c => c.CategoryId == dining).Amount);

        var receivable = Receivables.Balances(await f.Store.ReceivablesAsync(scope), await f.Store.AllocationsAsync(scope)).Single();
        Assert.Equal(60m, receivable.Outstanding);

        // Priya pays $60 into checking.
        var (_, unallocated) = await f.Ledger.RecordReimbursementAsync(checking.Id, priya.Id, new(2026, 6, 9), 60m, null);
        Assert.Equal(0m, unallocated);
        receivable = Receivables.Balances(await f.Store.ReceivablesAsync(scope), await f.Store.AllocationsAsync(scope)).Single();
        Assert.Equal(0m, receivable.Outstanding);

        flow = await f.Ledger.CashFlowAsync(scope, June1, June30, Opts);
        Assert.Equal(0m, flow.Income);                 // not income
        Assert.Equal(60m, flow.ReimbursementsReceived);
        Assert.Equal(40m, flow.PersonalSpending);
    }

    [Fact]
    public async Task Editing_shared_purchase_keeps_existing_reimbursement_links()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var dining = await f.CategoryIdAsync(me.Id, "Dining out");
        var sam = await f.Ledger.GetOrCreateCounterpartyAsync(me.Id, "Sam");
        var saved = (await f.Ledger.SaveAsync(new TransactionDraft
        {
            AccountId = card.Id, Date = new(2026, 6, 2), Amount = -50m, Payee = "Pizza",
            Lines = [new(dining, -25m), new(dining, -25m, Owner: SplitOwner.Other, CounterpartyId: sam.Id)],
        }))[0];
        await f.Ledger.RecordReimbursementAsync(checking.Id, sam.Id, new(2026, 6, 3), 25m, null);

        // Change the memo/payee only: allocation must survive.
        await f.Ledger.SaveAsync(new TransactionDraft
        {
            Id = saved.Id, AccountId = card.Id, Date = new(2026, 6, 2), Amount = -50m, Payee = "Pizza place",
            Lines = [new(dining, -25m), new(dining, -25m, Owner: SplitOwner.Other, CounterpartyId: sam.Id)],
        });
        var scope = ProfileScope.Single(me.Id);
        Assert.Single(await f.Store.AllocationsAsync(scope));
        Assert.Equal(0m, Receivables.Balances(await f.Store.ReceivablesAsync(scope), await f.Store.AllocationsAsync(scope)).Single().Outstanding);
    }

    [Fact]
    public async Task Search_filters_and_paging_work_on_encrypted_data()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var groceries = await f.CategoryIdAsync(me.Id, "Groceries");
        for (var i = 0; i < 30; i++)
            await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = June1.AddDays(i % 28), Amount = -(i + 1), Payee = i % 3 == 0 ? "Blue Bottle Coffee" : "Corner Market", Lines = [new(i % 3 == 0 ? null : groceries, -(i + 1))] });
        var scope = ProfileScope.Single(me.Id);

        var coffee = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, Text = "blue bot" });
        Assert.Equal(10, coffee.TotalCount);
        var uncategorized = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, UncategorizedOnly = true });
        Assert.Equal(10, uncategorized.TotalCount);
        var byCat = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, CategoryIds = [groceries] });
        Assert.Equal(20, byCat.TotalCount);
        var byAmount = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, Text = "$7.00" });
        Assert.Single(byAmount.Rows);
        var page2 = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, Limit = 10, Offset = 10 });
        Assert.Equal(10, page2.Rows.Count);
        Assert.Equal(30, page2.TotalCount);
        Assert.Equal(465m, page2.TotalOutflow);
        // Hostile search text must not break the FTS query.
        var weird = await f.Store.QueryAsync(new TransactionQuery { Scope = scope, Text = "\"; DROP TABLE transactions; -- NEAR( * OR" });
        Assert.NotNull(weird);
    }

    [Fact]
    public async Task Bulk_recategorize_and_audit_history()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var a = (await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = June1, Amount = -5m, Payee = "A" }))[0];
        var b = (await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = June1, Amount = -6m, Payee = "B" }))[0];
        var dining = await f.CategoryIdAsync(me.Id, "Dining out");
        var n = await f.Ledger.RecategorizeAsync([a.Id, b.Id], dining, ProfileScope.Single(me.Id));
        Assert.Equal(2, n);
        Assert.Equal(dining, (await f.Store.TransactionAsync(a.Id))!.Splits.Single().CategoryId);

        await f.Ledger.SaveAsync(new TransactionDraft { Id = a.Id, AccountId = checking.Id, Date = June1, Amount = -7m, Payee = "A", Lines = [new(dining, -7m)] });
        var audit = await f.Store.AuditAsync(a.Id.ToString(), 10);
        Assert.Contains(audit, e => e.Action == "update" && e.BeforeJson!.Contains("-5") && e.AfterJson!.Contains("-7"));
        Assert.Contains(audit, e => e.Action == "create");
    }

    [Fact]
    public async Task Invalid_transaction_does_not_partially_write()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        await Assert.ThrowsAsync<ValidationException>(() => f.Ledger.SaveAsync(new TransactionDraft
            { AccountId = checking.Id, Date = June1, Amount = -10m, Lines = [new(null, -4m), new(null, -5m)] }));
        Assert.Equal(0, (await f.Store.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(me.Id) })).TotalCount);
    }

    [Fact]
    public async Task Last4_rejects_full_account_numbers()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var me = await f.Ledger.EnsurePrimaryProfileAsync();
        await Assert.ThrowsAsync<ValidationException>(() => f.Ledger.CreateAccountAsync(me.Id, "X", AccountType.Checking, 0, June1, last4: "4111111111111111"));
    }

    [Fact]
    public async Task Monthly_cash_flow_groups_by_month()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 4, 15), Amount = -10m });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 5, 15), Amount = -20m });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 5, 16), Amount = 100m });
        var months = await f.Ledger.MonthlyCashFlowAsync(ProfileScope.Single(me.Id), new(2026, 4, 1), new(2026, 5, 31), Opts);
        Assert.Equal(2, months.Count);
        Assert.Equal(10m, months[0].Summary.GrossSpending);
        Assert.Equal(20m, months[1].Summary.GrossSpending);
        Assert.Equal(100m, months[1].Summary.Income);
    }
}
