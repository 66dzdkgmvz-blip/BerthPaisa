// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Accounts;

public sealed record AccountRowVm(AccountWithBalance Data, string ProfileName, bool ShowProfile)
{
    public Account Account => Data.Account;
    public string Name => Account.Name;
    public bool IsLiability => Account.Class == AccountClass.Liability;
    /// <summary>Liabilities are shown as the positive amount owed.</summary>
    public decimal DisplayBalance => IsLiability ? NetWorth.Owed(Data.Balance) : Data.Balance;
    public string BalanceCaption => IsLiability ? (DisplayBalance < 0 ? "credit balance" : "owed") : "";
    public string Detail => string.Join(" · ", new[] { Account.Type.DisplayName(), Account.Institution, Account.Last4 is null ? null : "••" + Account.Last4 }.Where(s => !string.IsNullOrEmpty(s)));
    public string Activity => Data.LastActivity is null ? "No transactions yet" : $"Last activity {Controls.Fmt.Date(Data.LastActivity.Value)}";
    public decimal? Utilization => Account.Type == AccountType.CreditCard && Account.CreditLimit is > 0 ? Math.Max(0, DisplayBalance) / Account.CreditLimit.Value : null;
    public string UtilizationText => Utilization is null ? "" : $"{MoneyMath.FormatPercent(Utilization.Value, 0)} of {MoneyMath.Format(Account.CreditLimit!.Value, whole: true)} limit";
    public bool IsArchived => Account.IsArchived;
}

public sealed record AccountGroupVm(string Title, string Icon, decimal Total, bool IsLiability, IReadOnlyList<AccountRowVm> Accounts);

public sealed partial class AccountsViewModel : WorkspacePageViewModel
{
    public AccountsViewModel(WorkspaceContext ctx, ShellViewModel shell) : base(ctx, shell) => _ = RefreshAsync();

    public override string Title => "Accounts";

    [ObservableProperty] public partial IReadOnlyList<AccountGroupVm> Groups { get; set; } = [];
    [ObservableProperty] public partial decimal Assets { get; set; }
    [ObservableProperty] public partial decimal Liabilities { get; set; }
    [ObservableProperty] public partial decimal NetWorthValue { get; set; }
    [ObservableProperty] public partial bool ShowArchived { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    partial void OnShowArchivedChanged(bool value) => _ = RefreshAsync();

    protected override async Task LoadAsync()
    {
        // Investment accounts show cash + holdings at their latest price, matching the dashboard's net worth.
        var balances = await Ctx.Investments.BalancesWithInvestmentsAsync(Ctx.Scope, WorkspaceContext.Today, ShowArchived);
        var nw = NetWorth.Compute(balances.Where(b => !b.Account.IsArchived).Select(b => new AccountBalance(b.Account, b.Balance)));
        Assets = nw.Assets;
        Liabilities = nw.Liabilities;
        NetWorthValue = nw.NetWorth;
        IsEmpty = balances.Count == 0;

        var rows = balances.Select(b => new AccountRowVm(b, Ctx.ProfileName(b.Account.ProfileId), Ctx.IsOverview)).ToList();
        Groups = GroupDefs
            .Select(g =>
            {
                var items = rows.Where(r => g.Types.Contains(r.Account.Type)).OrderBy(r => r.IsArchived).ThenBy(r => r.Account.SortOrder).ThenBy(r => r.Name).ToList();
                return new AccountGroupVm(g.Title, g.Icon, items.Where(i => !i.IsArchived).Sum(i => i.DisplayBalance), g.Liability, items);
            })
            .Where(g => g.Accounts.Count > 0)
            .ToList();
    }

    private static readonly (string Title, string Icon, bool Liability, AccountType[] Types)[] GroupDefs =
    [
        ("Cash", "Icon.Wallet", false, [AccountType.Checking, AccountType.Savings, AccountType.Cash]),
        ("Credit cards", "Icon.Card", true, [AccountType.CreditCard]),
        ("Loans", "Icon.Loans", true, [AccountType.Mortgage, AccountType.AutoLoan, AccountType.PersonalLoan, AccountType.StudentLoan, AccountType.OtherLoan]),
        ("Investments", "Icon.Investments", false, [AccountType.Investment, AccountType.Retirement]),
        ("Other assets", "Icon.Archive", false, [AccountType.OtherAsset]),
        ("Other liabilities", "Icon.Archive", true, [AccountType.OtherLiability]),
    ];

    [RelayCommand]
    private async Task AddAsync()
    {
        var dlg = new AccountEditorDialog(Ctx, null);
        if (await Ctx.Main.ShowDialogAsync(dlg))
        {
            Ctx.NotifyDataChanged();
            Ctx.Main.ShowToast($"{dlg.Name.Trim()} added.");
        }
    }

    [RelayCommand]
    private async Task EditAsync(AccountRowVm row)
    {
        var dlg = new AccountEditorDialog(Ctx, row.Account);
        if (await Ctx.Main.ShowDialogAsync(dlg)) Ctx.NotifyDataChanged();
    }

    [RelayCommand]
    private void Open(AccountRowVm row) => Shell.Navigate("transactions", new TransactionsNavigation { AccountId = row.Account.Id });

    [RelayCommand]
    private async Task ToggleArchiveAsync(AccountRowVm row)
    {
        if (!row.IsArchived)
        {
            var ok = await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Archive {row.Name}?",
                "Archived accounts are hidden from lists, net worth and safe-to-spend. Their transactions stay in your history and reports, and you can restore the account at any time.",
                "Archive"));
            if (!ok) return;
        }
        await Ctx.Ledger.SetAccountArchivedAsync(row.Account, !row.IsArchived);
        Ctx.NotifyDataChanged();
    }
}

public sealed partial class AccountEditorDialog : DialogViewModel
{
    private readonly WorkspaceContext _ctx;
    private readonly Account? _existing;

    public AccountEditorDialog(WorkspaceContext ctx, Account? existing)
    {
        _ctx = ctx;
        _existing = existing;
        Types = Enum.GetValues<AccountType>().Select(t => new AccountTypeOption(t, t.DisplayName())).ToList();
        if (existing is null)
        {
            Type = Types[0];
            OpeningDate = DateTime.Today;
            return;
        }
        Name = existing.Name;
        Type = Types.First(t => t.Type == existing.Type);
        Institution = existing.Institution ?? "";
        Last4 = existing.Last4 ?? "";
        var opening = existing.Class == AccountClass.Liability ? -existing.OpeningBalance : existing.OpeningBalance;
        OpeningBalance = opening.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        OpeningDate = existing.OpeningDate.ToDateTime(TimeOnly.MinValue);
        CreditLimit = existing.CreditLimit?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        IncludeInNetWorth = existing.IncludeInNetWorth;
        IncludeInSafeToSpend = existing.IncludeInSafeToSpend;
        Notes = existing.Notes ?? "";
    }

    public override string Title => _existing is null ? "Add account" : "Edit account";
    public override double DialogWidth => 520;
    public bool IsNew => _existing is null;
    public IReadOnlyList<AccountTypeOption> Types { get; }
    public string ProfileName => _existing is null ? _ctx.WriteProfile.Name : _ctx.ProfileName(_existing.ProfileId);

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLiability), nameof(IsCard), nameof(OpeningLabel))] public partial AccountTypeOption Type { get; set; }
    [ObservableProperty] public partial string Institution { get; set; } = "";
    [ObservableProperty] public partial string Last4 { get; set; } = "";
    [ObservableProperty] public partial string OpeningBalance { get; set; } = "0.00";
    [ObservableProperty] public partial DateTime? OpeningDate { get; set; }
    [ObservableProperty] public partial string CreditLimit { get; set; } = "";
    [ObservableProperty] public partial bool IncludeInNetWorth { get; set; } = true;
    [ObservableProperty] public partial bool IncludeInSafeToSpend { get; set; } = true;
    [ObservableProperty] public partial string Notes { get; set; } = "";

    public bool IsLiability => Type.Type.ClassOf() == AccountClass.Liability;
    public bool IsCard => Type.Type == AccountType.CreditCard;
    public string OpeningLabel => IsLiability ? "Amount owed on the opening date" : "Balance on the opening date";

    partial void OnTypeChanged(AccountTypeOption value)
    {
        if (_existing is null) IncludeInSafeToSpend = value.Type.IsLiquid();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var opening = MoneyMath.ParseUserAmount(OpeningBalance);
        if (opening is null) { Error = "Enter the opening balance as a number, for example 1250.00."; return; }
        decimal? limit = null;
        if (IsCard && !string.IsNullOrWhiteSpace(CreditLimit))
        {
            limit = MoneyMath.ParseUserAmount(CreditLimit);
            if (limit is null or < 0) { Error = "Enter the credit limit as a positive number."; return; }
        }
        var signed = IsLiability ? -opening.Value : opening.Value;   // liabilities are stored as negative balances
        var date = DateOnly.FromDateTime(OpeningDate ?? DateTime.Today);
        IsBusy = true;
        try
        {
            if (_existing is null)
            {
                var a = await _ctx.Ledger.CreateAccountAsync(_ctx.WriteProfile.Id, Name, Type.Type, signed, date, Institution, Last4, limit, notes: Notes);
                if (a.IncludeInSafeToSpend != IncludeInSafeToSpend || !IncludeInNetWorth)
                    await _ctx.Ledger.UpdateAccountAsync(a with { IncludeInSafeToSpend = IncludeInSafeToSpend, IncludeInNetWorth = IncludeInNetWorth });
            }
            else
            {
                await _ctx.Ledger.UpdateAccountAsync(_existing with
                {
                    Name = Name.Trim(), Type = Type.Type, Institution = Blank(Institution), Last4 = Blank(Last4), OpeningBalance = signed, OpeningDate = date,
                    CreditLimit = limit, IncludeInNetWorth = IncludeInNetWorth, IncludeInSafeToSpend = IncludeInSafeToSpend, Notes = Blank(Notes),
                });
            }
            Close(true);
        }
        catch (ValidationException ex) { Error = string.Join(" ", ex.Errors); }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Cancel() => Close(false);

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed record AccountTypeOption(AccountType Type, string Name);
