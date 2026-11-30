// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Start;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BerthPaisa.App.ViewModels;

/// <summary>
/// Top-level state machine: Welcome → Create/Lock → Shell. Locking always returns here and
/// replaces the whole visual tree so no financial view model or cached data survives.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    public MainWindowViewModel(AppHost host, IDesktopServices desktop)
    {
        Host = host;
        Desktop = desktop;
        GoToStart();
    }

    public AppHost Host { get; }
    public IDesktopServices Desktop { get; set; }
    public WorkspaceSession? Session { get; private set; }

    [ObservableProperty] public partial ViewModelBase Current { get; set; } = null!;
    [ObservableProperty] public partial DialogViewModel? Dialog { get; set; }
    [ObservableProperty] public partial string? Toast { get; set; }

    public bool IsUnlocked => Session is { IsDisposed: false };

    public void GoToStart(Guid? preferred = null)
    {
        var workspaces = Host.Store.List();
        Current = workspaces.Count == 0
            ? new WelcomeViewModel(this)
            : new LockViewModel(this, workspaces, preferred ?? Host.Preferences.LastWorkspaceId);
    }

    public void GoTo(ViewModelBase vm)
    {
        if (Current is IReleasable r && !ReferenceEquals(Current, vm)) r.Release();
        Current = vm;
    }

    public void EnterWorkspace(WorkspaceSession session, bool firstRun)
    {
        Session = session;
        Host.Preferences.LastWorkspaceId = session.Summary.Id;
        Host.SavePreferences();
        GoTo(new ShellViewModel(this, session, firstRun));
    }

    /// <summary>Locks immediately: disposes every workspace view model, closes the database, zeroes keys, wipes temp previews.</summary>
    public void Lock(string reason = "manual")
    {
        if (Session is null) return;
        var id = Session.Summary.Id;
        Dialog?.Close(false);
        Dialog = null;
        if (Current is IReleasable r) r.Release();
        Current = new LockingPlaceholderViewModel();
        Session.Dispose();
        Session = null;
        Host.WipeSessionTemp();
        Host.Log.Info("workspace.locked", ("reason", reason));
        GoToStart(id);
    }

    public async Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        Dialog = dialog;
        try { return await dialog.Completion; }
        finally { if (ReferenceEquals(Dialog, dialog)) Dialog = null; }
    }

    [ObservableProperty] public partial string? ToastActionLabel { get; set; }
    private Func<Task>? _toastAction;

    public async void ShowToast(string message, string? actionLabel = null, Func<Task>? action = null)
    {
        Toast = message;
        ToastActionLabel = actionLabel;
        _toastAction = action;
        await Task.Delay(action is null ? 3200 : 6500);
        if (Toast == message) { Toast = null; ToastActionLabel = null; _toastAction = null; }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task ToastActionAsync()
    {
        var a = _toastAction;
        Toast = null;
        ToastActionLabel = null;
        _toastAction = null;
        if (a is not null) await a();
    }
}

/// <summary>Blank state shown for the instant between tearing down the shell and showing the lock screen.</summary>
public sealed class LockingPlaceholderViewModel : ViewModelBase;
