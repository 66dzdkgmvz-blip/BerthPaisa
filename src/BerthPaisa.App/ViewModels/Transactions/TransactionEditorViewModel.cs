// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using System.Globalization;
using BerthPaisa.App.Services;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Transactions;

public sealed partial class SplitLineViewModel : ViewModelBase
{
    private readonly TransactionEditorViewModel _owner;

    public SplitLineViewModel(TransactionEditorViewModel owner, CategoryOption category, string amount, bool isOthers = false, string person = "", string memo = "", Guid? existingSplitPerson = null)
    {
        _owner = owner;
        Category = category;
        AmountText = amount;
        IsOthers = isOthers;
        Person = person;
        Memo = memo;
        _ = existingSplitPerson;
    }

    public IReadOnlyList<CategoryOption> Categories => _owner.Categories;
    [ObservableProperty] public partial CategoryOption Category { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; }
    [ObservableProperty] public partial bool IsOthers { get; set; }
    [ObservableProperty] public partial string Person { get; set; }
    [ObservableProperty] public partial string Memo { get; set; }

    partial void OnAmountTextChanged(string value) => _owner.RecalcRemaining();

    [RelayCommand] private void Remove() => _owner.RemoveLine(this);
}

/// <summary>
/// The inspector editor. The user always types a positive amount; the mode (spending, income, transfer) sets the sign.
/// Categories of either kind are allowed in either mode, so a refund is "Income" mode with a spending category.
/// </summary>
public sealed partial class TransactionEditorViewModel : ViewModelBase
{
    private readonly WorkspaceContext _ctx;
    private readonly Transaction? _existing;
    private readonly Action<IReadOnlyList<Transaction>?> _onDone;
    private readonly IReadOnlyList<Counterparty> _people;
    private CancellationTokenSource? _suggestCts;

    public TransactionEditorViewModel(WorkspaceContext ctx, IReadOnlyList<AccountOption> accounts, IReadOnlyList<CategoryOption> categories,
        IReadOnlyList<Counterparty> people, Transaction? existing, Transaction? transferPartner, Guid? defaultAccountId, Action<IReadOnlyList<Transaction>?> onDone)
    {
        _ctx = ctx;
        _existing = existing;
        _onDone = onDone;
        _people = people;
        Accounts = accounts;
        Categories = categories;
        Category = CategoryOption.None;

        if (existing is null)
        {
            Mode = "expense";
            Date = DateTime.Today;
            Account = accounts.FirstOrDefault(a => a.Id == defaultAccountId) ?? accounts.FirstOrDefault();
            return;
        }

        Date = existing.Date.ToDateTime(TimeOnly.MinValue);
        Payee = existing.Payee ?? "";
        Memo = existing.Memo ?? "";
        IsPending = existing.Status == TransactionStatus.Pending;
        TagsText = string.Join(", ", existing.Tags ?? []);
        AmountText = Math.Abs(existing.Amount).ToString("0.00", CultureInfo.InvariantCulture);
        IsReimbursement = existing.Kind == TransactionKind.Reimbursement;
        IsAdjustment = existing.Kind == TransactionKind.Adjustment;

        if (existing.Kind == TransactionKind.Transfer)
        {
            Mode = "transfer";
            // Show as From → To regardless of which leg was selected.
            var thisAcc = accounts.FirstOrDefault(a => a.Id == existing.AccountId);
            var otherAcc = accounts.FirstOrDefault(a => a.Id == transferPartner?.AccountId);
            if (existing.Amount < 0) { Account = thisAcc; TransferAccount = otherAcc; }
            else { Account = otherAcc; TransferAccount = thisAcc; }
            return;
        }

        Mode = existing.Amount < 0 ? "expense" : "income";
        Account = accounts.FirstOrDefault(a => a.Id == existing.AccountId);
        if (existing.Splits.Count == 1 && existing.Splits[0].Owner == SplitOwner.Self)
        {
            Category = categories.FirstOrDefault(c => c.Id == existing.Splits[0].CategoryId) ?? CategoryOption.None;
        }
        else
        {
            IsSplit = true;
            foreach (var s in existing.Splits)
                Lines.Add(new SplitLineViewModel(this, categories.FirstOrDefault(c => c.Id == s.CategoryId) ?? CategoryOption.None,
                    Math.Abs(s.Amount).ToString("0.00", CultureInfo.InvariantCulture), s.Owner == SplitOwner.Other,
                    people.FirstOrDefault(p => p.Id == s.CounterpartyId)?.Name ?? "", s.Memo ?? ""));
        }
    }

    public bool IsNew => _existing is null;
    public string Heading => _existing is null ? "New transaction" : IsReimbursement ? "Reimbursement" : "Transaction";
    public IReadOnlyList<AccountOption> Accounts { get; }
    public IReadOnlyList<CategoryOption> Categories { get; }
    public ObservableCollection<SplitLineViewModel> Lines { get; } = [];
    public bool IsReimbursement { get; }
    public bool IsAdjustment { get; }
    public bool CanChangeMode => !IsReimbursement && !IsAdjustment;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTransfer), nameof(ShowCategory), nameof(AccountLabel))] public partial string Mode { get; set; } = "expense";
    [ObservableProperty] public partial string AmountText { get; set; } = "";
    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial AccountOption? Account { get; set; }
    [ObservableProperty] public partial AccountOption? TransferAccount { get; set; }
    [ObservableProperty] public partial string Payee { get; set; } = "";
    [ObservableProperty] public partial string Memo { get; set; } = "";
    [ObservableProperty] public partial string TagsText { get; set; } = "";
    [ObservableProperty] public partial bool IsPending { get; set; }
    [ObservableProperty] public partial CategoryOption Category { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowCategory))] public partial bool IsSplit { get; set; }
    [ObservableProperty] public partial string? Remaining { get; set; }
    [ObservableProperty] public partial string? SuggestionText { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    private CategoryOption? _suggested;

    public bool IsTransfer => Mode == "transfer";
    public bool ShowCategory => !IsTransfer && !IsSplit && !IsReimbursement && !IsAdjustment;
    public string AccountLabel => IsTransfer ? "From account" : "Account";

    partial void OnAmountTextChanged(string value) => RecalcRemaining();

    partial void OnPayeeChanged(string value)
    {
        if (!IsNew || IsTransfer || IsSplit || Category.Id is not null) return;
        _ = SuggestAsync(value);
    }

    private async Task SuggestAsync(string payee)
    {
        _suggestCts?.Cancel();
        var cts = _suggestCts = new CancellationTokenSource();
        try { await Task.Delay(250, cts.Token); } catch (TaskCanceledException) { return; }
        var scope = Account?.ProfileId is Guid pid ? ProfileScope.Single(pid) : _ctx.Scope;
        var s = await _ctx.Ledger.SuggestCategoryAsync(scope, payee);
        if (cts.IsCancellationRequested) return;
        _suggested = s is null ? null : Categories.FirstOrDefault(c => c.Id == s.CategoryId);
        SuggestionText = _suggested is null ? null : $"{_suggested.Name} · {s!.Confidence:P0} — {s.Reason}";
    }

    [RelayCommand]
    private void ApplySuggestion()
    {
        if (_suggested is not null) Category = _suggested;
        SuggestionText = null;
    }

    [RelayCommand] private void SetMode(string mode) { if (CanChangeMode) Mode = mode; }

    [RelayCommand]
    private void StartSplit()
    {
        if (IsSplit) return;
        IsSplit = true;
        Lines.Clear();
        Lines.Add(new SplitLineViewModel(this, Category, AmountText));
        RecalcRemaining();
    }

    /// <summary>Quick action for "I paid, someone else owes part": two lines, half each by default.</summary>
    [RelayCommand]
    private void SplitWithSomeone()
    {
        var total = MoneyMath.ParseUserAmount(AmountText) ?? 0;
        var halves = MoneyMath.Allocate(Math.Abs(total), 2);
        IsSplit = true;
        Lines.Clear();
        Lines.Add(new SplitLineViewModel(this, Category, halves[0].ToString("0.00", CultureInfo.InvariantCulture)));
        Lines.Add(new SplitLineViewModel(this, Category, halves[1].ToString("0.00", CultureInfo.InvariantCulture), isOthers: true));
        RecalcRemaining();
    }

    [RelayCommand]
    private void AddLine()
    {
        var rem = (MoneyMath.ParseUserAmount(AmountText) ?? 0) - Lines.Sum(l => MoneyMath.ParseUserAmount(l.AmountText) ?? 0);
        Lines.Add(new SplitLineViewModel(this, CategoryOption.None, Math.Max(0, rem).ToString("0.00", CultureInfo.InvariantCulture)));
        RecalcRemaining();
    }

    public void RemoveLine(SplitLineViewModel line)
    {
        Lines.Remove(line);
        if (Lines.Count == 0) IsSplit = false;
        else if (Lines.Count == 1 && !Lines[0].IsOthers)
        {
            Category = Lines[0].Category;
            Lines.Clear();
            IsSplit = false;
        }
        RecalcRemaining();
    }

    public void RecalcRemaining()
    {
        if (!IsSplit) { Remaining = null; return; }
        var total = MoneyMath.ParseUserAmount(AmountText) ?? 0;
        var sum = Lines.Sum(l => MoneyMath.ParseUserAmount(l.AmountText) ?? 0);
        var rem = total - sum;
        Remaining = rem == 0 ? "Lines add up to the total." : rem > 0 ? $"{MoneyMath.Format(rem)} not yet assigned" : $"Lines exceed the total by {MoneyMath.Format(-rem)}";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var amount = MoneyMath.ParseUserAmount(AmountText);
        if (amount is null or 0) { Error = "Enter an amount, for example 42.50."; return; }
        if (Account?.Id is null) { Error = "Choose an account."; return; }
        if (Date is null) { Error = "Choose a date."; return; }
        var abs = Math.Abs(amount.Value);
        var sign = Mode == "income" || IsReimbursement || (IsAdjustment && _existing!.Amount > 0) ? 1 : -1;
        var signed = sign * abs;

        IsBusy = true;
        try
        {
            var lines = new List<SplitDraft>();
            if (IsSplit && !IsTransfer)
            {
                foreach (var l in Lines)
                {
                    var la = MoneyMath.ParseUserAmount(l.AmountText);
                    if (la is null) { Error = "Each split line needs an amount."; return; }
                    Guid? person = null;
                    if (l.IsOthers)
                    {
                        if (string.IsNullOrWhiteSpace(l.Person)) { Error = "Enter who owes each shared line."; return; }
                        if (sign > 0) { Error = "Someone else's share can only be part of a purchase (spending)."; return; }
                        person = (await _ctx.Ledger.GetOrCreateCounterpartyAsync(Account.ProfileId!.Value, l.Person)).Id;
                    }
                    lines.Add(new SplitDraft(l.Category.Id, sign * Math.Abs(la.Value), l.Memo, l.IsOthers ? SplitOwner.Other : SplitOwner.Self, person));
                }
            }
            else if (!IsTransfer)
            {
                lines.Add(new SplitDraft(Category.Id, signed));
            }

            var kind = IsTransfer ? TransactionKind.Transfer : IsReimbursement ? TransactionKind.Reimbursement : IsAdjustment ? TransactionKind.Adjustment : TransactionKind.Standard;
            var draft = new TransactionDraft
            {
                Id = _existing?.Id,
                AccountId = Account.Id.Value,
                Date = DateOnly.FromDateTime(Date.Value),
                Amount = IsTransfer ? -abs : signed,
                Payee = Payee,
                Memo = Memo,
                Kind = kind,
                Status = IsPending ? TransactionStatus.Pending : TransactionStatus.Cleared,
                Lines = lines,
                TransferAccountId = IsTransfer ? TransferAccount?.Id : null,
                Tags = TagsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            };
            var saved = await _ctx.Ledger.SaveAsync(draft);
            _ctx.NotifyDataChanged();
            _onDone(saved);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors.Distinct()); }
        catch (Exception ex)
        {
            _ctx.Host.Log.Error("transaction.save.failed", ex);
            Error = "The transaction could not be saved.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (_existing is null) return;
        var ids = await _ctx.Ledger.DeleteAsync([_existing.Id]);
        _ctx.NotifyDataChanged();
        _onDone(null);
        _ctx.Main.ShowToast(ids.Count > 1 ? "Transfer deleted (both accounts)." : "Transaction deleted.", "Undo", async () =>
        {
            await _ctx.Ledger.UndoDeleteAsync(ids);
            _ctx.NotifyDataChanged();
        });
    }

    [RelayCommand] private void Cancel() => _onDone(null);

    public IReadOnlyList<string> PeopleNames => _people.Select(p => p.Name).ToList();
}
