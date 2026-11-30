// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Application.Ledger;

public sealed record SplitDraft(Guid? CategoryId, decimal Amount, string? Memo = null, SplitOwner Owner = SplitOwner.Self, Guid? CounterpartyId = null);

/// <summary>What the transaction editor submits. Amount sign: negative = money out of the account.</summary>
public sealed record TransactionDraft
{
    public Guid? Id { get; init; }
    public required Guid AccountId { get; init; }
    public required DateOnly Date { get; init; }
    public required decimal Amount { get; init; }
    public string? Payee { get; init; }
    public string? Memo { get; init; }
    public TransactionKind Kind { get; init; } = TransactionKind.Standard;
    public TransactionStatus Status { get; init; } = TransactionStatus.Cleared;
    public IReadOnlyList<SplitDraft> Lines { get; init; } = [];
    /// <summary>For transfers: the other account. The draft's Amount is from AccountId's perspective.</summary>
    public Guid? TransferAccountId { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// Ledger use cases. Validates with domain rules, keeps transfers symmetric, preserves reimbursement links,
/// and records an audit entry for every change. Never moves real money.
/// </summary>
public sealed class LedgerService(ILedgerStore store, Func<DateOnly> today)
{
    public ILedgerStore Store { get; } = store;

    // ---------------- Profiles ----------------

    /// <summary>Ensures the workspace has a primary profile with default categories. Returns it.</summary>
    public async Task<Profile> EnsurePrimaryProfileAsync(string defaultName = "Me")
    {
        var profiles = await Store.ProfilesAsync(includeArchived: true);
        var primary = profiles.FirstOrDefault(p => p.IsPrimary);
        if (primary is not null) return primary;
        return await CreateProfileAsync(defaultName, ProfileKind.Self, isPrimary: profiles.Count == 0);
    }

    public async Task<Profile> CreateProfileAsync(string name, ProfileKind kind, bool isPrimary = false, string color = "#0A72E8")
    {
        name = name.Trim();
        if (name.Length is 0 or > 80) throw new ValidationException(["Profile names must be 1–80 characters."]);
        var existing = await Store.ProfilesAsync(includeArchived: true);
        if (existing.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ValidationException(["A profile with that name already exists."]);
        var p = new Profile(Guid.CreateVersion7(), name, kind, color, isPrimary, existing.Count);
        await Store.InsertProfileAsync(p);
        foreach (var c in DefaultCategories.For(p.Id)) await Store.InsertCategoryAsync(c);
        await Store.AppendAuditAsync(p.Id, "profile", p.Id.ToString(), "create", "Profile created");
        return p;
    }

    public async Task RenameProfileAsync(Profile p, string name, string? color = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80) throw new ValidationException(["Profile names must be 1–80 characters."]);
        await Store.UpdateProfileAsync(p with { Name = name, Color = color ?? p.Color });
        await Store.AppendAuditAsync(p.Id, "profile", p.Id.ToString(), "update", "Profile renamed");
    }

    // ---------------- Accounts ----------------

    public async Task<Account> CreateAccountAsync(Guid profileId, string name, AccountType type, decimal openingBalance, DateOnly openingDate,
        string? institution = null, string? last4 = null, decimal? creditLimit = null, string currency = "USD", string? notes = null)
    {
        var a = new Account(Guid.CreateVersion7(), profileId, name.Trim(), type, Clean(institution), Clean(last4), currency,
            openingBalance, openingDate, creditLimit, IncludeInSafeToSpend: type.IsLiquid(), Notes: Clean(notes));
        ValidateAccount(a);
        await Store.InsertAccountAsync(a);
        await Store.AppendAuditAsync(profileId, "account", a.Id.ToString(), "create", $"{type.DisplayName()} account created");
        return a;
    }

    public async Task UpdateAccountAsync(Account a)
    {
        ValidateAccount(a);
        var before = await Store.AccountAsync(a.Id) ?? throw new ValidationException(["The account no longer exists."]);
        if (before.ProfileId != a.ProfileId) throw new ValidationException(["Accounts cannot be moved between profiles."]);
        await Store.UpdateAccountAsync(a);
        await Store.AppendAuditAsync(a.ProfileId, "account", a.Id.ToString(), "update", "Account details changed");
    }

    public async Task SetAccountArchivedAsync(Account a, bool archived)
    {
        await Store.UpdateAccountAsync(a with { IsArchived = archived });
        await Store.AppendAuditAsync(a.ProfileId, "account", a.Id.ToString(), archived ? "delete" : "restore", archived ? "Account archived" : "Account restored");
    }

    private static void ValidateAccount(Account a)
    {
        var e = new List<string>();
        if (a.Name.Length is 0 or > 100) e.Add("Account names must be 1–100 characters.");
        if (a.Last4 is not null && (a.Last4.Length != 4 || !a.Last4.All(char.IsAsciiDigit))) e.Add("Use exactly the last four digits, or leave it blank. Never enter a full account number.");
        if (a.CreditLimit is < 0) e.Add("A credit limit cannot be negative.");
        if (decimal.Round(a.OpeningBalance, 2) != a.OpeningBalance) e.Add("The opening balance can have at most two decimal places.");
        if (e.Count > 0) throw new ValidationException(e);
    }

    // ---------------- Categories / people ----------------

    public async Task<Category> CreateCategoryAsync(Guid profileId, string name, CategoryKind kind, Guid? parentId = null, bool essential = false)
    {
        name = name.Trim();
        if (name.Length is 0 or > 60) throw new ValidationException(["Category names must be 1–60 characters."]);
        var c = new Category(Guid.CreateVersion7(), profileId, parentId, name, kind, essential);
        await Store.InsertCategoryAsync(c);
        return c;
    }

    public async Task<Counterparty> GetOrCreateCounterpartyAsync(Guid profileId, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80) throw new ValidationException(["Enter the person's name (up to 80 characters)."]);
        var existing = (await Store.CounterpartiesAsync(ProfileScope.Single(profileId)))
            .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var cp = new Counterparty(Guid.CreateVersion7(), profileId, name);
        await Store.InsertCounterpartyAsync(cp);
        return cp;
    }

    // ---------------- Transactions ----------------

    /// <summary>Creates or updates a transaction (or both legs of a transfer). Returns the saved transaction(s).</summary>
    public async Task<IReadOnlyList<Transaction>> SaveAsync(TransactionDraft d)
    {
        var account = await Store.AccountAsync(d.AccountId) ?? throw new ValidationException(["Choose an account."]);
        if (account.IsArchived) throw new ValidationException(["This account is archived. Restore it before adding transactions."]);
        var existing = d.Id is Guid id ? await Store.TransactionAsync(id) : null;
        if (d.Id is not null && existing is null) throw new ValidationException(["The transaction no longer exists."]);

        // Converting an existing transfer into something else (or vice versa) is done as delete + create to keep legs consistent.
        if (existing is not null && (existing.Kind == TransactionKind.Transfer) != (d.Kind == TransactionKind.Transfer))
        {
            await DeleteAsync([existing.Id]);
            return await SaveAsync(d with { Id = null });
        }

        if (d.Kind == TransactionKind.Transfer) return await SaveTransferAsync(d, account, existing);

        var txId = existing?.Id ?? Guid.CreateVersion7();
        var lines = d.Lines.Count > 0 ? d.Lines : [new SplitDraft(null, d.Amount)];
        var splits = lines.Select((l, i) => new Split(
                existing?.Splits.ElementAtOrDefault(i)?.Id ?? Guid.CreateVersion7(), l.CategoryId, l.Amount, Clean(l.Memo), l.Owner,
                l.Owner == SplitOwner.Other ? l.CounterpartyId : null,
                l.Owner == SplitOwner.Other ? KeepStatus(existing?.Splits.ElementAtOrDefault(i)) : ReimbursementStatus.None))
            .ToList();
        var tx = new Transaction(txId, account.ProfileId, account.Id, d.Date, d.Amount, account.Currency, Clean(d.Payee), Clean(d.Memo),
            d.Kind, d.Status, splits, Tags: d.Tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ImportBatchId: existing?.ImportBatchId, CounterpartyId: existing?.CounterpartyId);
        await ValidateCategoriesAsync(tx);
        TransactionRules.EnsureValid(tx, account);

        if (existing is null) await Store.InsertAsync([tx], "Transaction added");
        else await Store.ReplaceAsync([tx], "Transaction edited");
        return [tx];
    }

    private static ReimbursementStatus KeepStatus(Split? previous) =>
        previous is { Owner: SplitOwner.Other } ? previous.Reimbursement : ReimbursementStatus.Expected;

    private async Task ValidateCategoriesAsync(Transaction tx)
    {
        var ids = tx.Splits.Where(s => s.CategoryId is not null).Select(s => s.CategoryId!.Value).Distinct().ToList();
        if (ids.Count == 0) return;
        var cats = (await Store.CategoriesAsync(ProfileScope.Single(tx.ProfileId), includeArchived: true)).Select(c => c.Id).ToHashSet();
        if (ids.Any(i => !cats.Contains(i))) throw new ValidationException(["A category does not belong to this profile."]);
        var people = (await Store.CounterpartiesAsync(ProfileScope.Single(tx.ProfileId))).Select(c => c.Id).ToHashSet();
        if (tx.Splits.Any(s => s.CounterpartyId is Guid p && !people.Contains(p))) throw new ValidationException(["A person does not belong to this profile."]);
    }

    private async Task<IReadOnlyList<Transaction>> SaveTransferAsync(TransactionDraft d, Account from, Transaction? existing)
    {
        if (d.TransferAccountId is null) throw new ValidationException(["Choose the other account for this transfer."]);
        var to = await Store.AccountAsync(d.TransferAccountId.Value) ?? throw new ValidationException(["The other account no longer exists."]);
        if (to.Id == from.Id) throw new ValidationException(["Choose two different accounts for a transfer."]);
        if (to.ProfileId != from.ProfileId)
            throw new ValidationException(["Transfers move money between accounts in the same profile. Record money given to another person as an expense or a shared split instead."]);
        if (to.Currency != from.Currency) throw new ValidationException(["Transfers between currencies are not supported in this version."]);

        Guid group, fromId, toId;
        if (existing is not null)
        {
            var legs = await Store.TransferGroupAsync(existing.TransferGroupId!.Value);
            group = existing.TransferGroupId!.Value;
            fromId = existing.Id;
            toId = legs.FirstOrDefault(l => l.Id != existing.Id)?.Id ?? Guid.CreateVersion7();
        }
        else
        {
            group = Guid.CreateVersion7();
            fromId = Guid.CreateVersion7();
            toId = Guid.CreateVersion7();
        }

        var memo = Clean(d.Memo);
        var a = new Transaction(fromId, from.ProfileId, from.Id, d.Date, d.Amount, from.Currency, Clean(d.Payee) ?? $"Transfer to {to.Name}", memo,
            TransactionKind.Transfer, d.Status, [new Split(Guid.CreateVersion7(), null, d.Amount)], group);
        var b = new Transaction(toId, to.ProfileId, to.Id, d.Date, -d.Amount, to.Currency, Clean(d.Payee) is null ? $"Transfer from {from.Name}" : Clean(d.Payee), memo,
            TransactionKind.Transfer, d.Status, [new Split(Guid.CreateVersion7(), null, -d.Amount)], group);
        TransactionRules.EnsureValid(a, from);
        TransactionRules.EnsureValid(b, to);
        var pairErrors = TransactionRules.ValidateTransfer(a, b);
        if (pairErrors.Count > 0) throw new ValidationException(pairErrors);

        if (existing is null) await Store.InsertAsync([a, b], "Transfer added");
        else
        {
            var legs = await Store.TransferGroupAsync(group);
            if (legs.Count == 2) await Store.ReplaceAsync([a, b], "Transfer edited");
            else
            {
                // Repair a half-transfer by replacing what exists and inserting the missing leg.
                await Store.ReplaceAsync([a], "Transfer edited");
                await Store.InsertAsync([b], "Transfer leg restored");
            }
        }
        return [a, b];
    }

    /// <summary>Soft-deletes transactions (and the other leg of any transfer). Returns ids for undo.</summary>
    public async Task<IReadOnlyList<Guid>> DeleteAsync(IReadOnlyList<Guid> ids)
    {
        var all = new HashSet<Guid>(ids);
        foreach (var id in ids)
        {
            var t = await Store.TransactionAsync(id);
            if (t?.TransferGroupId is Guid g)
                foreach (var leg in await Store.TransferGroupAsync(g)) all.Add(leg.Id);
        }
        var list = all.ToList();
        await Store.SoftDeleteAsync(list, list.Count == 1 ? "Transaction deleted" : $"{list.Count} transactions deleted");
        return list;
    }

    public Task UndoDeleteAsync(IReadOnlyList<Guid> ids) => Store.RestoreAsync(ids, "Delete undone");

    public Task<int> RecategorizeAsync(IReadOnlyList<Guid> ids, Guid? categoryId, ProfileScope scope) => Store.SetCategoryAsync(ids, categoryId, scope);

    /// <summary>
    /// Records money received from someone who owed a share of an earlier purchase, and allocates it to their
    /// open shares (oldest first). The incoming money is classified as a reimbursement, not income.
    /// </summary>
    public async Task<(Transaction Transaction, decimal Unallocated)> RecordReimbursementAsync(Guid accountId, Guid counterpartyId, DateOnly date, decimal amount, string? memo)
    {
        var account = await Store.AccountAsync(accountId) ?? throw new ValidationException(["Choose the account the money arrived in."]);
        var scope = ProfileScope.Single(account.ProfileId);
        var people = await Store.CounterpartiesAsync(scope);
        var person = people.FirstOrDefault(p => p.Id == counterpartyId) ?? throw new ValidationException(["Choose who reimbursed you."]);
        var tx = new Transaction(Guid.CreateVersion7(), account.ProfileId, account.Id, date, amount, account.Currency, person.Name, Clean(memo),
            TransactionKind.Reimbursement, TransactionStatus.Cleared, [new Split(Guid.CreateVersion7(), null, amount)], CounterpartyId: person.Id);
        TransactionRules.EnsureValid(tx, account);
        var open = (await Store.ReceivablesAsync(scope)).Where(r => r.CounterpartyId == person.Id);
        var (allocs, left) = Receivables.AllocateFifo(tx.Id, amount, open, await Store.AllocationsAsync(scope));
        await Store.InsertReimbursementAsync(tx, allocs);
        return (tx, left);
    }

    // ---------------- Read models ----------------

    public async Task<CashFlowSummary> CashFlowAsync(ProfileScope scope, DateOnly from, DateOnly to, CashFlowOptions options) =>
        CashFlow.Summarize(await Store.FlowLinesAsync(scope, from, to), options);

    public async Task<IReadOnlyList<MonthlyFlow>> MonthlyCashFlowAsync(ProfileScope scope, DateOnly from, DateOnly to, CashFlowOptions options) =>
        (await Store.MonthlyFlowLinesAsync(scope, from, to))
            .GroupBy(x => (x.Year, x.Month))
            .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g => new MonthlyFlow(g.Key.Year, g.Key.Month, CashFlow.Summarize(g.Select(x => x.Line), options)))
            .ToList();

    public async Task<NetWorthSummary> NetWorthAsync(ProfileScope scope, DateOnly? asOf = null)
    {
        var balances = await Store.BalancesAsync(scope, asOf ?? today());
        return NetWorth.Compute(balances.Select(b => new AccountBalance(b.Account, b.Balance)));
    }

    public async Task<Suggestions.CategorySuggestion?> SuggestCategoryAsync(ProfileScope scope, string? payee) =>
        Suggestions.SuggestCategory(payee, await Store.PayeeHistoryAsync(scope, 5000), today());

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
