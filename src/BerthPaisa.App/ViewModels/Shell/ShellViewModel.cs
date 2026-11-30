// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.ObjectModel;
using Avalonia.Input;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Accounts;
using BerthPaisa.App.ViewModels.Dashboard;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Shell;

public sealed record NavItem(string Key, string Title, string Icon, string Group, Func<object?, PageViewModel> Create, string? Shortcut = null);

public sealed record NavHeader(string Title);

public sealed partial class ShellViewModel : ViewModelBase, IReleasable
{
    private readonly MainWindowViewModel _main;
    private bool _released;
    private object? _pendingParameter;

    public ShellViewModel(MainWindowViewModel main, WorkspaceSession session, bool firstRun)
    {
        _main = main;
        Context = new WorkspaceContext(main, session);
        SidebarCollapsed = main.Host.Preferences.SidebarCollapsed;
        NavItems = new ObservableCollection<NavItem>(BuildNavigation());
        NavEntries = NavItems.GroupBy(n => n.Group)
            .SelectMany(g => g.Key.Length == 0 ? g.Cast<object>() : g.Cast<object>().Prepend(new NavHeader(g.Key)))
            .ToList();
        _ = InitializeAsync(firstRun);
    }

    public WorkspaceContext Context { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    public IReadOnlyList<object> NavEntries { get; }
    public string WorkspaceName => Context.Session.Summary.Name;
    public bool IsDemo => Context.IsDemo;
    public string AppName => Brand.AppName;

    [ObservableProperty] public partial TopBarViewModel? TopBar { get; set; }
    [ObservableProperty] public partial NavItem? SelectedNav { get; set; }
    [ObservableProperty] public partial PageViewModel? CurrentPage { get; set; }
    [ObservableProperty] public partial bool SidebarCollapsed { get; set; }
    [ObservableProperty] public partial bool IsReady { get; set; }

    /// <summary>Bound to the sidebar list; headers are not selectable.</summary>
    public object? SelectedEntry
    {
        get => SelectedNav;
        set
        {
            if (value is NavItem item) SelectedNav = item;
            OnPropertyChanged();
        }
    }

    private IEnumerable<NavItem> BuildNavigation()
    {
        yield return new("dashboard", "Dashboard", "Icon.Dashboard", "", _ => new DashboardViewModel(Context, this), "Ctrl+1");
        yield return new("transactions", "Transactions", "Icon.Transactions", "", p => new TransactionsViewModel(Context, this, p as TransactionsNavigation), "Ctrl+2");
        yield return new("accounts", "Accounts", "Icon.Accounts", "", _ => new AccountsViewModel(Context, this), "Ctrl+3");
        yield return new("budgets", "Budgets", "Icon.Budgets", "Plan", _ => new Budgets.BudgetsViewModel(Context, this), "Ctrl+4");
        yield return new("cashflow", "Bills & Cash Flow", "Icon.Bills", "Plan", _ => new CashFlow.CashFlowViewModel(Context, this), "Ctrl+5");
        yield return new("goals", "Goals & Planning", "Icon.Goals", "Plan", _ => new Goals.GoalsViewModel(Context, this), "Ctrl+6");
        yield return new("scenarios", "Scenarios", "Icon.Planning", "Plan", _ => new Scenarios.ScenariosViewModel(Context, this));
        yield return new("cards", "Credit Cards", "Icon.Card", "Debt", _ => new Debt.CreditCardsViewModel(Context, this), "Ctrl+7");
        yield return new("loans", "Loans & Financing", "Icon.Loans", "Debt", _ => new Debt.LoansViewModel(Context, this), "Ctrl+8");
        yield return new("investments", "Investments", "Icon.Investments", "Invest", _ => new Investments.InvestmentsViewModel(Context, this), "Ctrl+9");
        yield return new("reports", "Reports", "Icon.Reports", "Records", _ => new Reports.ReportsViewModel(Context, this));
        yield return new("spreadsheets", "Spreadsheet Center", "Icon.Spreadsheet", "Records", _ => new Data.SpreadsheetsViewModel(Context, this));
        yield return new("documents", "Documents", "Icon.Documents", "Records", _ => new Data.DocumentsViewModel(Context, this));
        yield return new("settings", "Settings", "Icon.Settings", "System", p => new SettingsViewModel(Context, p as string), "Ctrl+,");
    }

    private async Task InitializeAsync(bool firstRun)
    {
        try
        {
            await Context.InitializeAsync();
            TopBar = new TopBarViewModel(this);
            Context.ScopeChanged += (_, _) => TopBar?.Rebuild();
            IsReady = true;
            if (_pendingKey is not null) Navigate(_pendingKey, _pendingParameter);
            else SelectedNav = NavItems.First();
            _pendingKey = null;
            _ = firstRun;
        }
        catch (ObjectDisposedException) { /* locked during start-up */ }
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        OnPropertyChanged(nameof(SelectedEntry));
        if (value is null || _released || !IsReady) return;
        CurrentPage?.Release();
        var p = _pendingParameter;
        _pendingParameter = null;
        CurrentPage = value.Create(p);
    }

    partial void OnSidebarCollapsedChanged(bool value)
    {
        _main.Host.Preferences.SidebarCollapsed = value;
        _main.Host.SavePreferences();
    }

    private string? _pendingKey;

    public void Navigate(string key, object? parameter = null)
    {
        var item = NavItems.FirstOrDefault(n => n.Key == key);
        if (item is null) return;
        if (!IsReady)
        {
            // Requested before the workspace finished loading: apply once ready.
            _pendingKey = key;
            _pendingParameter = parameter;
            return;
        }
        if (ReferenceEquals(item, SelectedNav))
        {
            CurrentPage?.Release();
            CurrentPage = item.Create(parameter);
            return;
        }
        _pendingParameter = parameter;
        SelectedNav = item;
    }

    /// <summary>The platform's shortcut modifier: ⌘ on macOS, Ctrl elsewhere.</summary>
    public static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    public void HandleShortcut(KeyEventArgs e)
    {
        if (e.KeyModifiers != CommandModifier) return;
        switch (e.Key)
        {
            case Key.D1: Navigate("dashboard"); break;
            case Key.D2: Navigate("transactions"); break;
            case Key.D3: Navigate("accounts"); break;
            case Key.D4: Navigate("budgets"); break;
            case Key.D5: Navigate("cashflow"); break;
            case Key.D6: Navigate("goals"); break;
            case Key.D7: Navigate("cards"); break;
            case Key.D8: Navigate("loans"); break;
            case Key.D9: Navigate("investments"); break;
            case Key.OemComma: Navigate("settings"); break;
            case Key.N: Navigate("transactions", new TransactionsNavigation { NewTransaction = true }); break;
            case Key.K: OpenPalette(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Opens the command palette / global search (Ctrl+K).</summary>
    [RelayCommand]
    public void OpenPalette(string? text = null)
    {
        if (!IsReady || _main.Dialog is not null) return;
        _ = _main.ShowDialogAsync(new CommandPaletteViewModel(this, text));
    }

    [RelayCommand] private void ToggleSidebar() => SidebarCollapsed = !SidebarCollapsed;
    [RelayCommand] private void Lock() => _main.Lock();

    public void Release()
    {
        _released = true;
        CurrentPage?.Release();
        CurrentPage = null;
    }
}

/// <summary>Base for pages that show workspace data: refreshes on scope or data changes and unsubscribes on release.</summary>
public abstract class WorkspacePageViewModel : PageViewModel
{
    private CancellationTokenSource? _debounce;

    protected WorkspacePageViewModel(WorkspaceContext ctx, ShellViewModel shell)
    {
        Ctx = ctx;
        Shell = shell;
        Ctx.ScopeChanged += OnContextChanged;
        Ctx.DataChanged += OnContextChanged;
    }

    protected WorkspaceContext Ctx { get; }
    protected ShellViewModel Shell { get; }
    public bool IsOverview => Ctx.IsOverview;
    public string ScopeLabel => Ctx.IsOverview ? "All profiles" : Ctx.ActiveProfile!.Name;

    private async void OnContextChanged(object? sender, EventArgs e)
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        try { await Task.Delay(60, cts.Token); }
        catch (TaskCanceledException) { return; }
        OnPropertyChanged(nameof(IsOverview));
        OnPropertyChanged(nameof(ScopeLabel));
        await RefreshAsync();
    }

    protected override void OnLoadFailed(Exception ex) => Ctx.Host.Log.Error("page.load.failed", ex, ("module", GetType().Name));

    public override void Release()
    {
        Ctx.ScopeChanged -= OnContextChanged;
        Ctx.DataChanged -= OnContextChanged;
        _debounce?.Cancel();
    }
}
