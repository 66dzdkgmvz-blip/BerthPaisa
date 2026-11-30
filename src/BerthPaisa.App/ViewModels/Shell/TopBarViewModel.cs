// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.Domain.Ledger;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Shell;

public sealed record ProfileOption(Profile? Profile, string Name, string Caption)
{
    public bool IsOverview => Profile is null;
}

/// <summary>Window top bar: profile scope switcher, global search and quick add.</summary>
public sealed partial class TopBarViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    private bool _syncing;

    public TopBarViewModel(ShellViewModel shell)
    {
        _shell = shell;
        Rebuild();
        Ctx.DataChanged += (_, _) => _ = RefreshNotificationsAsync();
        Ctx.ScopeChanged += (_, _) => _ = RefreshNotificationsAsync();
        Ctx.SettingsChanged += (_, _) => _ = RefreshNotificationsAsync();
        _ = RefreshNotificationsAsync();
    }

    // ---------------- Notification center ----------------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(NotificationCount), nameof(HasNotifications), nameof(NotificationBadge))]
    public partial IReadOnlyList<Application.Notifications.AppNotification> Notifications { get; set; } = [];
    public int NotificationCount => Notifications.Count;
    public bool HasNotifications => Notifications.Count > 0;
    public string NotificationBadge => Notifications.Count > 9 ? "9+" : Notifications.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string NotificationsLabel => HasNotifications ? $"Notifications ({NotificationCount})" : "Notifications";

    public async Task RefreshNotificationsAsync()
    {
        try
        {
            var list = await Ctx.Notifications.BuildAsync(Ctx.Scope, Ctx.Current);
            // The demo holds only fictional data and can't be backed up, so it gets no backup reminder.
            Notifications = Ctx.IsDemo ? list.Where(n => n.Kind != Application.Notifications.NotificationKinds.Backup).ToList() : list;
            OnPropertyChanged(nameof(NotificationsLabel));
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Ctx.Host.Log.Error("notifications.refresh.failed", ex); }
    }

    [RelayCommand]
    private async Task DismissNotificationAsync(Application.Notifications.AppNotification n)
    {
        await Ctx.Notifications.State.DismissAsync(n.Key);
        await RefreshNotificationsAsync();
    }

    [RelayCommand]
    private void OpenNotification(Application.Notifications.AppNotification n)
    {
        if (n.Page is null) return;
        var parts = n.Page.Split(':', 2);
        _shell.Navigate(parts[0], parts.Length > 1 ? parts[1] : null);
    }

    private WorkspaceContext Ctx => _shell.Context;

    [ObservableProperty] public partial IReadOnlyList<ProfileOption> Profiles { get; set; } = [];
    [ObservableProperty] public partial ProfileOption? SelectedProfile { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";

    public bool ShowProfiles => Profiles.Count > 2;

    public void Rebuild()
    {
        _syncing = true;
        var list = Ctx.Profiles.Select(p => new ProfileOption(p, p.Name, p.IsPrimary ? "Your profile" : p.Kind.ToString())).ToList();
        list.Add(new ProfileOption(null, "All profiles", "Combined overview"));
        Profiles = list;
        SelectedProfile = list.FirstOrDefault(o => o.Profile?.Id == Ctx.ActiveProfile?.Id && (o.Profile is not null || Ctx.ActiveProfile is null));
        OnPropertyChanged(nameof(ShowProfiles));
        _syncing = false;
    }

    partial void OnSelectedProfileChanged(ProfileOption? value)
    {
        if (_syncing || value is null) return;
        Ctx.SetScope(value.Profile);
    }

    [RelayCommand]
    private void Search()
    {
        var text = SearchText.Trim();
        if (text.Length == 0) return;
        _shell.Navigate("transactions", new TransactionsNavigation { Text = text });
        SearchText = "";
    }

    [RelayCommand]
    private void QuickAdd() => _shell.Navigate("transactions", new TransactionsNavigation { NewTransaction = true });
}

/// <summary>Parameters for opening the Transactions page from elsewhere.</summary>
public sealed record TransactionsNavigation
{
    public string? Text { get; init; }
    public Guid? AccountId { get; init; }
    public Guid? CategoryId { get; init; }
    public bool NewTransaction { get; init; }
    public bool SharedTab { get; init; }
    public Guid? ImportBatchId { get; init; }
}
