// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.ViewModels;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Settings;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.App.Services;

/// <summary>
/// Everything a page needs for the currently unlocked workspace. Created on unlock, discarded on lock.
/// Holds the active profile scope: a single profile (default: the user's own) or the unified overview of all profiles.
/// </summary>
public sealed class WorkspaceContext
{
    public WorkspaceContext(MainWindowViewModel main, WorkspaceSession session)
    {
        Main = main;
        Session = session;
        Settings = new SettingsRepository(session);
        Store = new SqliteLedgerStore(session);
        Ledger = new LedgerService(Store, () => Today);
        PlanningStore = new SqlitePlanningStore(session);
        Planning = new Application.Planning.PlanningService(Store, Ledger, PlanningStore, () => Today);
        Debt = new Application.Debt.DebtService(Store, Ledger, new SqliteDebtStore(session), () => Today);
        PublicStore = new SqlitePublicDataStore(session);
        PublicData = new Application.PublicData.PublicDataService(main.Host.PublicProvider, PublicStore, () => DateTimeOffset.UtcNow);
        Investments = new Application.Investments.InvestmentService(Store, new SqliteInvestmentStore(session), () => Today);
        // Goals and net worth value investment accounts at cash + holdings rather than the ledger cash balance alone.
        Planning.Balances = Investments.BalancesWithInvestmentsAsync;
        Scenarios = new Application.Scenarios.ScenarioService(Store, Planning, Debt, Investments, new SqliteScenarioStore(session), () => Today);
        Import = new Application.Import.ImportService(Store, new SqliteImportStore(session), async reason => { await session.CreateCheckpointAsync(reason); });
        Documents = new Application.Documents.DocumentService(Store, new SqliteAttachmentStore(session));
        Reports = new Application.Reports.ReportService(Store, Investments, () => DateTimeOffset.UtcNow);
        Notifications = new Application.Notifications.NotificationService(Planning, Debt, PublicData, new SqliteNotificationStateStore(session), () => Today);
    }

    public Application.Notifications.NotificationService Notifications { get; }

    public Application.Import.ImportService Import { get; }
    public Application.Documents.DocumentService Documents { get; }
    public Application.Reports.ReportService Reports { get; }

    /// <summary>Names of the profiles in the current scope, as shown on exports.</summary>
    public string ScopeNames => ActiveProfile?.Name ?? string.Join(", ", Profiles.Select(p => p.Name));

    public Application.Investments.InvestmentService Investments { get; }
    public Application.Scenarios.ScenarioService Scenarios { get; }

    public Application.Debt.DebtService Debt { get; }
    public Application.PublicData.IPublicDataStore PublicStore { get; }
    public Application.PublicData.PublicDataService PublicData { get; }

    /// <summary>
    /// Refreshes public benchmarks in the background if the user enabled it. Only public series ids are sent.
    /// Failures are recorded and surfaced as stale data, never as errors that block the app.
    /// </summary>
    public async Task RefreshPublicDataIfEnabledAsync(bool force = false)
    {
        if (!Current.PublicDataEnabled) return;
        try
        {
            var (updated, failed, _) = await PublicData.RefreshAsync(force, CancellationToken.None);
            if (updated > 0 || failed > 0) Host.Log.Info("publicdata.refresh", ("count", updated), ("rejected", failed));
            if (updated > 0) NotifyDataChanged();
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Host.Log.Error("publicdata.refresh.failed", ex); }
    }

    public Application.Planning.IPlanningStore PlanningStore { get; }
    public Application.Planning.PlanningService Planning { get; }

    /// <summary>Key used to store per-scope preferences such as dashboard layouts.</summary>
    public string ScopeKey => ActiveProfile is null ? "all" : "profile:" + ActiveProfile.Id;

    public MainWindowViewModel Main { get; }
    public AppHost Host => Main.Host;
    public WorkspaceSession Session { get; }
    public ISettingsRepository Settings { get; }
    public ILedgerStore Store { get; }
    public LedgerService Ledger { get; }
    public WorkspaceSettings Current { get; private set; } = new();
    public bool IsDemo => Session.Summary.IsDemo;

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    public IReadOnlyList<Profile> Profiles { get; private set; } = [];
    public Profile PrimaryProfile => Profiles.First(p => p.IsPrimary);

    /// <summary>The selected profile, or null for the unified overview.</summary>
    public Profile? ActiveProfile { get; private set; }
    public ProfileScope Scope => ActiveProfile is null ? ProfileScope.All(Profiles.Select(p => p.Id)) : ProfileScope.Single(ActiveProfile.Id);
    public bool IsOverview => ActiveProfile is null;

    /// <summary>Profile used for new records: the active profile, or the primary profile in overview mode.</summary>
    public Profile WriteProfile => ActiveProfile ?? PrimaryProfile;

    public CashFlowOptions CashFlowOptions => new(Current.PersonalSpendingExcludesOthersShare, Current.ReimbursementsAsIncome);

    public event EventHandler<WorkspaceSettings>? SettingsChanged;
    public event EventHandler? ScopeChanged;
    public event EventHandler? DataChanged;

    public async Task InitializeAsync()
    {
        Current = await Settings.LoadAsync();
        Session.Checkpoints.Retention = Math.Max(1, Current.CheckpointRetention);
        await Ledger.EnsurePrimaryProfileAsync();
        await ReloadProfilesAsync();
        ActiveProfile = PrimaryProfile;
        SettingsChanged?.Invoke(this, Current);
        _ = RefreshPublicDataIfEnabledAsync();
    }

    public async Task ReloadProfilesAsync()
    {
        Profiles = await Store.ProfilesAsync();
        if (ActiveProfile is not null) ActiveProfile = Profiles.FirstOrDefault(p => p.Id == ActiveProfile.Id) ?? PrimaryProfile;
    }

    public void SetScope(Profile? profile)
    {
        ActiveProfile = profile;
        ScopeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplySettings(WorkspaceSettings s)
    {
        Current = s;
        SettingsChanged?.Invoke(this, s);
    }

    public async Task UpdateSettingsAsync(Func<WorkspaceSettings, WorkspaceSettings> change)
    {
        var s = change(await Settings.LoadAsync());
        await Settings.SaveAsync(s);
        ApplySettings(s);
    }

    /// <summary>Call after any write so open pages refresh their figures.</summary>
    public void NotifyDataChanged() => DataChanged?.Invoke(this, EventArgs.Empty);

    public string ProfileName(Guid id) => Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "";
}
