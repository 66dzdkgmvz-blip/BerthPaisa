// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Services;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Transactions;

public sealed record SharedItemVm(Guid SplitId, string Date, string Description, decimal Share, decimal Received, ReimbursementStatus Status)
{
    public decimal Outstanding => Share - Received;
    public string StatusLabel => Outstanding <= 0 ? "Settled" : Status switch
    {
        ReimbursementStatus.Requested => "Requested",
        ReimbursementStatus.Forgiven => "Forgiven",
        _ => Received > 0 ? "Partly repaid" : "Expected",
    };
    public bool IsOpen => Outstanding > 0 && Status != ReimbursementStatus.Forgiven;
}

public sealed record PersonBalanceVm(Counterparty Person, decimal Outstanding, decimal Owed, decimal Received, IReadOnlyList<SharedItemVm> Items, string ProfileName, bool ShowProfile);

/// <summary>"Shared &amp; owed": money other people owe you for their share of purchases you paid for.</summary>
public sealed partial class SharedViewModel(WorkspaceContext ctx) : ViewModelBase
{
    [ObservableProperty] public partial IReadOnlyList<PersonBalanceVm> People { get; set; } = [];
    [ObservableProperty] public partial decimal TotalOutstanding { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    public async Task RefreshAsync()
    {
        try
        {
            var scope = ctx.Scope;
            var receivables = await ctx.Store.ReceivablesAsync(scope);
            var allocations = await ctx.Store.AllocationsAsync(scope);
            var people = await ctx.Store.CounterpartiesAsync(scope);
            var byId = people.ToDictionary(p => p.Id);
            var alloc = allocations.GroupBy(a => a.SplitId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
            var descriptions = await DescribeAsync(receivables.Select(r => r.SplitId).ToHashSet());
            var balances = Receivables.Balances(receivables, allocations);

            People = receivables.GroupBy(r => r.CounterpartyId)
                .Where(g => byId.ContainsKey(g.Key))
                .Select(g =>
                {
                    var b = balances.FirstOrDefault(x => x.CounterpartyId == g.Key);
                    var items = g.OrderByDescending(r => r.Date)
                        .Select(r => new SharedItemVm(r.SplitId, Controls.Fmt.Date(r.Date), descriptions.GetValueOrDefault(r.SplitId, "Shared purchase"), r.OtherShare, alloc.GetValueOrDefault(r.SplitId), r.Status))
                        .ToList();
                    var person = byId[g.Key];
                    return new PersonBalanceVm(person, b?.Outstanding ?? 0, b?.Owed ?? 0, b?.Received ?? 0, items, ctx.ProfileName(person.ProfileId), ctx.IsOverview);
                })
                .OrderByDescending(p => p.Outstanding)
                .ToList();
            TotalOutstanding = People.Sum(p => p.Outstanding);
            IsEmpty = People.Count == 0;
        }
        catch (ObjectDisposedException) { }
    }

    private async Task<Dictionary<Guid, string>> DescribeAsync(HashSet<Guid> splitIds)
    {
        // Read the shared transactions once and label each split with "Payee · Account".
        var page = await ctx.Store.QueryAsync(new TransactionQuery { Scope = ctx.Scope, SharedOnly = true, Limit = 2000 });
        var result = new Dictionary<Guid, string>();
        foreach (var row in page.Rows)
        {
            var tx = await ctx.Store.TransactionAsync(row.Id);
            if (tx is null) continue;
            foreach (var s in tx.Splits.Where(s => splitIds.Contains(s.Id)))
                result[s.Id] = $"{row.Payee ?? "Purchase"} · {row.AccountName}";
        }
        return result;
    }

    [RelayCommand]
    private async Task RecordAsync(PersonBalanceVm person)
    {
        var accounts = (await ctx.Store.AccountsAsync(ProfileScope.Single(person.Person.ProfileId))).Where(a => a.Type.IsLiquid()).ToList();
        if (accounts.Count == 0)
        {
            ctx.Main.ShowToast("Add a checking, savings or cash account to receive the money into.");
            return;
        }
        var dlg = new RecordReimbursementDialog(ctx, person, accounts);
        if (await ctx.Main.ShowDialogAsync(dlg))
        {
            ctx.NotifyDataChanged();
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task MarkRequestedAsync(SharedItemVm item)
    {
        await ctx.Store.SetReimbursementStatusAsync(item.SplitId, ReimbursementStatus.Requested);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ForgiveAsync(SharedItemVm item)
    {
        var ok = await ctx.Main.ShowDialogAsync(new Settings.ConfirmDialog("Forgive this share?",
            "It stops being owed to you and becomes part of your own spending. You can change it back later by editing the transaction.", "Forgive"));
        if (!ok) return;
        await ctx.Store.SetReimbursementStatusAsync(item.SplitId, ReimbursementStatus.Forgiven);
        ctx.NotifyDataChanged();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ReopenAsync(SharedItemVm item)
    {
        await ctx.Store.SetReimbursementStatusAsync(item.SplitId, ReimbursementStatus.Expected);
        ctx.NotifyDataChanged();
        await RefreshAsync();
    }

    public void Release() { }
}

public sealed partial class RecordReimbursementDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly PersonBalanceVm _person;

    public RecordReimbursementDialog(WorkspaceContext ctx, PersonBalanceVm person, IReadOnlyList<Account> accounts)
    {
        _ctx = ctx;
        _person = person;
        Accounts = accounts.Select(a => new AccountOption(a.Id, a.Name, a.Type.DisplayName(), a.ProfileId, a.Type)).ToList();
        Account = Accounts[0];
        AmountText = Math.Max(0, person.Outstanding).ToString("0.00", CultureInfo.InvariantCulture);
        Date = DateTime.Today;
    }

    public override string Title => $"Money received from {_person.Person.Name}";
    public string Explanation => $"{_person.Person.Name} currently owes {MoneyMath.Format(_person.Outstanding)}. The payment is applied to their oldest shares first and is recorded as a reimbursement, not income.";
    public IReadOnlyList<AccountOption> Accounts { get; }
    [ObservableProperty] public partial AccountOption Account { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; }
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string Memo { get; set; } = "";

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var amount = MoneyMath.ParseUserAmount(AmountText);
        if (amount is null or <= 0) { Error = "Enter the amount received."; return; }
        IsBusy = true;
        try
        {
            var (_, left) = await _ctx.Ledger.RecordReimbursementAsync(Account.Id!.Value, _person.Person.Id, DateOnly.FromDateTime(Date ?? DateTime.Today), amount.Value, Memo);
            if (left > 0) _ctx.Main.ShowToast($"{MoneyMath.Format(left)} was more than {_person.Person.Name} owed and is not applied to any shared item.");
            Close(true);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Cancel() => Close(false);
}
