// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using System.Text.Json;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Transactions;

public sealed record TransactionRowVm(TransactionRow Row, string ProfileName, bool ShowProfile)
{
    public Guid Id => Row.Id;
    public string Date => Controls.Fmt.Date(Row.Date);
    public string Payee => Row.Payee ?? (Row.Kind == TransactionKind.Transfer ? "Transfer" : "—");
    public string Category => Row.CategoryLabel;
    public string Account => Row.AccountName;
    public string? Memo => Row.Memo;
    public string? Tags => Row.Tags;
    public decimal Amount => Row.Amount;
    public bool IsInflow => Row.Amount > 0;
    public bool IsTransfer => Row.Kind == TransactionKind.Transfer;
    public bool IsUncategorized => Row.CategoryLabel == "Uncategorized";
    public bool IsPending => Row.Status == TransactionStatus.Pending;
    public bool HasOthersShare => Row.HasOthersShare;
    public bool IsImported => Row.ImportBatchId is not null;
    public string Subtitle => $"{Row.CategoryLabel} · {Row.AccountName}";
}

/// <summary>Visible-column preferences for the transaction table (saved inside the workspace).</summary>
public sealed partial class ColumnSettings : ObservableObject
{
    [ObservableProperty] public partial bool Date { get; set; } = true;
    [ObservableProperty] public partial bool Account { get; set; } = true;
    [ObservableProperty] public partial bool Category { get; set; } = true;
    [ObservableProperty] public partial bool Memo { get; set; }
    [ObservableProperty] public partial bool Tags { get; set; }
}

public sealed partial class TransactionsViewModel : WorkspacePageViewModel
{
    private const string ColumnsKey = "ui.transactions.columns";
    private const int PageSize = 200;
    private IReadOnlyList<Category> _categories = [];
    private IReadOnlyList<Counterparty> _people = [];
    private bool _suspend;
    private CancellationTokenSource? _searchCts;

    public TransactionsViewModel(WorkspaceContext ctx, ShellViewModel shell, TransactionsNavigation? nav) : base(ctx, shell)
    {
        Shared = new SharedViewModel(ctx);
        _suspend = true;
        Period = PeriodOption.All[nav is null || nav.Text is null && nav.AccountId is null && nav.ImportBatchId is null ? 0 : 5];
        KindFilter = KindFilterOption.All[0];
        SearchText = nav?.Text ?? "";
        _pendingAccountId = nav?.AccountId;
        _pendingCategoryId = nav?.CategoryId;
        if (nav?.CategoryId is not null) Period = PeriodOption.All[0];
        _importBatch = nav?.ImportBatchId;
        Tab = nav?.SharedTab == true ? "shared" : "list";
        _suspend = false;
        Columns.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowMemoCol));
            OnPropertyChanged(nameof(ShowCategoryCol));
            OnPropertyChanged(nameof(ShowAccountCol));
            OnPropertyChanged(nameof(ShowTagsCol));
            _ = SaveColumnsAsync();
        };
        _ = InitAsync(nav?.NewTransaction == true);
        if (Tab == "shared") _ = Shared.RefreshAsync();
    }

    public override string Title => "Transactions";

    private Guid? _pendingAccountId;
    private Guid? _pendingCategoryId;
    private Guid? _importBatch;

    public ObservableCollection<TransactionRowVm> Rows { get; } = [];
    public ColumnSettings Columns { get; } = new();
    public IReadOnlyList<PeriodOption> Periods => PeriodOption.All;
    public IReadOnlyList<KindFilterOption> KindFilters => KindFilterOption.All;
    public SharedViewModel Shared { get; }

    [ObservableProperty] public partial string Tab { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AccountOption> AccountFilters { get; set; } = [AccountOption.AllAccounts];
    [ObservableProperty] public partial AccountOption AccountFilter { get; set; } = AccountOption.AllAccounts;
    [ObservableProperty] public partial IReadOnlyList<CategoryOption> CategoryFilters { get; set; } = [];
    [ObservableProperty] public partial CategoryOption? CategoryFilter { get; set; }
    [ObservableProperty] public partial PeriodOption Period { get; set; }
    [ObservableProperty] public partial KindFilterOption KindFilter { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; }
    [ObservableProperty] public partial TransactionSort Sort { get; set; } = TransactionSort.DateDesc;
    [ObservableProperty] public partial int TotalCount { get; set; }
    [ObservableProperty] public partial decimal TotalInflow { get; set; }
    [ObservableProperty] public partial decimal TotalOutflow { get; set; }
    [ObservableProperty] public partial bool HasMore { get; set; }
    [ObservableProperty] public partial TransactionRowVm? Selected { get; set; }
    [ObservableProperty] public partial TransactionEditorViewModel? Editor { get; set; }
    [ObservableProperty] public partial int SelectedCount { get; set; }
    [ObservableProperty] public partial bool HasAccounts { get; set; } = true;
    [ObservableProperty] public partial bool ShowColumnsMenu { get; set; }
    [ObservableProperty] public partial string? ImportFilterLabel { get; set; }

    public IList<object> SelectedItems { get; } = new ObservableCollection<object>();

    /// <summary>Set by the view when the table is narrow; rows then show category and account as a subtitle.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMemoCol), nameof(ShowCategoryCol), nameof(ShowAccountCol), nameof(ShowTagsCol))]
    public partial bool Compact { get; set; }

    public bool ShowMemoCol => Columns.Memo && !Compact;
    public bool ShowCategoryCol => Columns.Category && !Compact;
    public bool ShowAccountCol => Columns.Account && !Compact;
    public bool ShowTagsCol => Columns.Tags && !Compact;
    public bool IsEmpty => TotalCount == 0 && !IsLoading;
    public bool IsFiltered => !string.IsNullOrWhiteSpace(SearchText) || AccountFilter.Id is not null || CategoryFilter?.Id is not null || KindFilter.Key != "all" || _importBatch is not null;

    partial void OnTotalCountChanged(int value) => OnPropertyChanged(nameof(IsEmpty));
    partial void OnAccountFilterChanged(AccountOption value) => Reload();
    partial void OnCategoryFilterChanged(CategoryOption? value) => Reload();
    partial void OnPeriodChanged(PeriodOption value) => Reload();
    partial void OnKindFilterChanged(KindFilterOption value) => Reload();
    partial void OnSortChanged(TransactionSort value) => Reload();
    partial void OnTabChanged(string value) { if (value == "shared" && !_suspend) _ = Shared.RefreshAsync(); }

    partial void OnSearchTextChanged(string value)
    {
        if (_suspend) return;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _ = Task.Delay(250, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Avalonia.Threading.Dispatcher.UIThread.Post(Reload); }, TaskScheduler.Default);
    }

    partial void OnSelectedChanged(TransactionRowVm? value)
    {
        if (value is not null && SelectedItems.Count <= 1) _ = OpenEditorAsync(value.Id);
    }

    private void Reload()
    {
        if (_suspend) return;
        OnPropertyChanged(nameof(IsFiltered));
        _ = RefreshAsync();
    }

    private async Task InitAsync(bool openNew)
    {
        await LoadColumnsAsync();
        await RefreshAsync();
        if (openNew) await NewAsync();
    }

    protected override async Task LoadAsync()
    {
        var accounts = await Ctx.Store.AccountsAsync(Ctx.Scope);
        _categories = await Ctx.Store.CategoriesAsync(Ctx.Scope);
        _people = await Ctx.Store.CounterpartiesAsync(Ctx.Scope);
        HasAccounts = accounts.Count > 0;

        _suspend = true;
        var accountOptions = accounts.Select(a => ToOption(a)).ToList();
        AccountFilters = [AccountOption.AllAccounts, .. accountOptions];
        if (_pendingAccountId is Guid pending) { AccountFilter = AccountFilters.FirstOrDefault(a => a.Id == pending) ?? AccountOption.AllAccounts; _pendingAccountId = null; }
        else AccountFilter = AccountFilters.FirstOrDefault(a => a.Id == AccountFilter.Id) ?? AccountOption.AllAccounts;
        var cats = CategoryOption.Build(_categories, includeNone: false);
        CategoryFilters = [new CategoryOption(null, "All categories", "", null, false), .. cats];
        var wantedCategory = _pendingCategoryId ?? CategoryFilter?.Id;
        _pendingCategoryId = null;
        CategoryFilter = CategoryFilters.FirstOrDefault(c => c.Id == wantedCategory) ?? CategoryFilters[0];
        _suspend = false;

        ImportFilterLabel = _importBatch is null ? null : "Showing rows from one import";
        var page = await Ctx.Store.QueryAsync(BuildQuery(0));
        Rows.Clear();
        foreach (var r in page.Rows) Rows.Add(new TransactionRowVm(r, Ctx.ProfileName(r.ProfileId), Ctx.IsOverview));
        TotalCount = page.TotalCount;
        TotalInflow = page.TotalInflow;
        TotalOutflow = page.TotalOutflow;
        HasMore = Rows.Count < TotalCount;
    }

    private AccountOption ToOption(Account a) =>
        new(a.Id, a.Name, Ctx.IsOverview ? $"{Ctx.ProfileName(a.ProfileId)} · {a.Type.DisplayName()}" : a.Type.DisplayName(), a.ProfileId, a.Type);

    private TransactionQuery BuildQuery(int offset)
    {
        var (from, to) = Period.Range(WorkspaceContext.Today);
        var catIds = CategoryFilter?.Id is Guid cid
            ? _categories.Where(c => c.Id == cid || c.ParentId == cid).Select(c => c.Id).ToList()
            : null;
        return new TransactionQuery
        {
            Scope = Ctx.Scope, From = from, To = to, Text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
            AccountIds = AccountFilter.Id is Guid aid ? [aid] : null,
            CategoryIds = catIds,
            Kinds = KindFilter.Key switch
            {
                "spending" => [TransactionKind.Standard],
                "transfer" => [TransactionKind.Transfer],
                "reimbursement" => [TransactionKind.Reimbursement],
                _ => null,
            },
            SharedOnly = KindFilter.Key == "shared",
            UncategorizedOnly = KindFilter.Key == "uncategorized",
            ImportBatchId = _importBatch,
            Sort = Sort, Offset = offset, Limit = PageSize,
        };
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        var page = await Ctx.Store.QueryAsync(BuildQuery(Rows.Count));
        foreach (var r in page.Rows) Rows.Add(new TransactionRowVm(r, Ctx.ProfileName(r.ProfileId), Ctx.IsOverview));
        HasMore = Rows.Count < page.TotalCount;
    }

    [RelayCommand]
    private void SortBy(string column)
    {
        Sort = (column, Sort) switch
        {
            ("date", TransactionSort.DateDesc) => TransactionSort.DateAsc,
            ("date", _) => TransactionSort.DateDesc,
            ("amount", TransactionSort.AmountDesc) => TransactionSort.AmountAsc,
            ("amount", _) => TransactionSort.AmountDesc,
            ("payee", _) => TransactionSort.Payee,
            _ => TransactionSort.DateDesc,
        };
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _suspend = true;
        SearchText = "";
        AccountFilter = AccountOption.AllAccounts;
        CategoryFilter = CategoryFilters.FirstOrDefault();
        KindFilter = KindFilterOption.All[0];
        _importBatch = null;
        _suspend = false;
        Reload();
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        var accounts = await Ctx.Store.AccountsAsync(Ctx.Scope);
        if (accounts.Count == 0)
        {
            Ctx.Main.ShowToast("Add an account first, then record transactions in it.");
            Shell.Navigate("accounts");
            return;
        }
        Selected = null;
        Editor = BuildEditor(accounts, null, null);
    }

    private async Task OpenEditorAsync(Guid id)
    {
        var tx = await Ctx.Store.TransactionAsync(id);
        if (tx is null) return;
        Transaction? partner = null;
        if (tx.TransferGroupId is Guid g) partner = (await Ctx.Store.TransferGroupAsync(g)).FirstOrDefault(t => t.Id != tx.Id);
        var accounts = await Ctx.Store.AccountsAsync(ProfileScope.Single(tx.ProfileId), includeArchived: true);
        _categories = await Ctx.Store.CategoriesAsync(ProfileScope.Single(tx.ProfileId));
        _people = await Ctx.Store.CounterpartiesAsync(ProfileScope.Single(tx.ProfileId));
        Editor = BuildEditor(accounts, tx, partner);
    }

    private TransactionEditorViewModel BuildEditor(IReadOnlyList<Account> accounts, Transaction? tx, Transaction? partner) =>
        new(Ctx, accounts.Select(ToOption).ToList(), CategoryOption.Build(_categories.Where(c => tx is null ? (Ctx.IsOverview ? c.ProfileId == Ctx.WriteProfile.Id : true) : c.ProfileId == tx.ProfileId)),
            _people, tx, partner, AccountFilter.Id, saved =>
            {
                Editor = null;
                Selected = null;
                if (saved is not null) Ctx.Main.ShowToast(tx is null ? "Transaction added." : "Changes saved.");
            });

    public void OnSelectionChanged()
    {
        SelectedCount = SelectedItems.Count;
        if (SelectedCount > 1) Editor = null;
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var ids = SelectedItems.OfType<TransactionRowVm>().Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        if (ids.Count > 1 && !await Ctx.Main.ShowDialogAsync(new ConfirmDialog($"Delete {ids.Count} transactions?",
                "They are removed from balances and reports. You can undo this right after.", "Delete", destructive: true)))
            return;
        var deleted = await Ctx.Ledger.DeleteAsync(ids);
        Ctx.NotifyDataChanged();
        Ctx.Main.ShowToast($"{deleted.Count} transaction(s) deleted.", "Undo", async () =>
        {
            await Ctx.Ledger.UndoDeleteAsync(deleted);
            Ctx.NotifyDataChanged();
        });
    }

    [RelayCommand]
    private async Task RecategorizeSelectedAsync()
    {
        var rows = SelectedItems.OfType<TransactionRowVm>().ToList();
        if (rows.Count == 0) return;
        if (rows.Select(r => r.Row.ProfileId).Distinct().Count() > 1)
        {
            Ctx.Main.ShowToast("Select transactions from one profile to change their category together.");
            return;
        }
        var pid = rows[0].Row.ProfileId;
        var dlg = new PickCategoryDialog(CategoryOption.Build(_categories.Where(c => c.ProfileId == pid)), rows.Count);
        if (!await Ctx.Main.ShowDialogAsync(dlg) || dlg.Selected is null) return;
        var n = await Ctx.Ledger.RecategorizeAsync(rows.Select(r => r.Id).ToList(), dlg.Selected.Id, ProfileScope.Single(pid));
        Ctx.NotifyDataChanged();
        var skipped = rows.Count - n;
        Ctx.Main.ShowToast(skipped == 0 ? $"Category changed on {n} transaction(s)." : $"Category changed on {n}; {skipped} split, transfer or reimbursement row(s) were left unchanged.");
    }

    [RelayCommand] private void ToggleColumns() => ShowColumnsMenu = !ShowColumnsMenu;
    [RelayCommand] private void ShowTab(string tab) => Tab = tab;

    private async Task LoadColumnsAsync()
    {
        var raw = await Ctx.Settings.GetAsync(ColumnsKey);
        if (raw is null) return;
        try
        {
            var c = JsonSerializer.Deserialize<Dictionary<string, bool>>(raw);
            if (c is null) return;
            Columns.Date = c.GetValueOrDefault("date", true);
            Columns.Account = c.GetValueOrDefault("account", true);
            Columns.Category = c.GetValueOrDefault("category", true);
            Columns.Memo = c.GetValueOrDefault("memo");
            Columns.Tags = c.GetValueOrDefault("tags");
        }
        catch (JsonException) { }
    }

    private Task SaveColumnsAsync() => Ctx.Settings.SetAsync(ColumnsKey, JsonSerializer.Serialize(new Dictionary<string, bool>
    {
        ["date"] = Columns.Date, ["account"] = Columns.Account, ["category"] = Columns.Category, ["memo"] = Columns.Memo, ["tags"] = Columns.Tags,
    }));

    public override void Release()
    {
        base.Release();
        Shared.Release();
    }
}

public sealed partial class PickCategoryDialog(IReadOnlyList<CategoryOption> categories, int count) : DialogViewModel
{
    public override string Title => "Change category";
    public string Message => $"Set the category on {count} selected transaction(s). Split transactions are skipped and keep their lines.";
    public IReadOnlyList<CategoryOption> Categories { get; } = categories;
    [ObservableProperty] public partial CategoryOption? Selected { get; set; }
    [RelayCommand] private void Apply() { if (Selected is not null) Close(true); }
    [RelayCommand] private void Cancel() => Close(false);
}
