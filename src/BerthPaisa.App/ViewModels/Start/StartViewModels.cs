// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Start;

public sealed partial class WelcomeViewModel(MainWindowViewModel main) : ViewModelBase
{
    public string AppName => Brand.AppName;
    public string CreatorLine => Brand.CreatorLine;
    public string Copyright => Brand.CopyrightNotice;

    [RelayCommand]
    private void Create() => main.GoTo(new CreateWorkspaceViewModel(main, isDemo: false));

    [RelayCommand]
    private void OpenDemo() => main.GoTo(new DemoWorkspaceViewModel(main));

    [RelayCommand]
    private void RestoreBackup() => main.GoTo(new RestoreBackupViewModel(main));
}

public sealed partial class CreateWorkspaceViewModel(MainWindowViewModel main, bool isDemo) : ViewModelBase
{
    public bool HasExistingWorkspaces => main.Host.Store.List().Count > 0;
    public int MinimumLength => PasswordPolicy.MinimumLength;

    [ObservableProperty] public partial string Name { get; set; } = "My finances";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Strength), nameof(StrengthLabel))] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Confirm { get; set; } = "";
    [ObservableProperty] public partial bool Reveal { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public int Strength => PasswordStrength.Score(Password);
    public string StrengthLabel => Password.Length == 0 ? "" : PasswordStrength.Label(Strength);

    [RelayCommand]
    private void Back() => main.GoToStart();

    [RelayCommand]
    private async Task CreateAsync()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(Name)) { Error = "Give the workspace a name."; return; }
        if (Password.Length < PasswordPolicy.MinimumLength) { Error = $"Use at least {PasswordPolicy.MinimumLength} characters."; return; }
        if (Password != Confirm) { Error = "The passwords do not match."; return; }
        IsBusy = true;
        try
        {
            var name = Name; var password = Password;
            var created = await Task.Run(() => main.Host.Store.Create(name, password, isDemo));
            var session = await main.Host.Store.UnlockAsync(created.Workspace.Id, UnlockMethod.Password, password);
            Password = Confirm = "";
            main.GoTo(new RecoveryKeyViewModel(main, session, created.RecoveryKey));
        }
        catch (WorkspaceException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            main.Host.Log.Error("workspace.create.failed", ex);
            Error = "The workspace could not be created. Check that there is free disk space and try again.";
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Shows the one-time recovery key and requires the user to prove they recorded it.</summary>
public sealed partial class RecoveryKeyViewModel(MainWindowViewModel main, WorkspaceSession session, string recoveryKey) : ViewModelBase
{
    public string RecoveryKey { get; } = recoveryKey;
    public string[] Groups => RecoveryKey.Split('-');
    public string ExpectedConfirmation => string.Join("-", Groups[^2..]);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Confirmed))] public partial string ConfirmText { get; set; } = "";
    [ObservableProperty] public partial bool Copied { get; set; }

    public bool Confirmed =>
        Infrastructure.Crypto.RecoveryKey.Normalize(ConfirmText) == Infrastructure.Crypto.RecoveryKey.Normalize(ExpectedConfirmation);

    [RelayCommand]
    private async Task CopyAsync()
    {
        await main.Desktop.CopyTextAsync(RecoveryKey);
        Copied = true;
        main.ShowToast("Recovery key copied. Paste it somewhere safe, then clear your clipboard.");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var path = await main.Desktop.PickSaveFileAsync("Save recovery key", $"{Brand.AppName} recovery key.txt", new FileType("Text file", "*.txt"));
        if (path is null) return;
        await File.WriteAllTextAsync(path,
            $"{Brand.AppName} recovery key\r\nWorkspace: {session.Summary.Name}\r\nCreated: {DateTime.Now:yyyy-MM-dd}\r\n\r\n{RecoveryKey}\r\n\r\n" +
            "Anyone with this key and a copy of your workspace or backup can read your financial data.\r\n" +
            "Store it offline (printed, or in a password manager). Do not keep it next to your backups.\r\n");
        main.ShowToast("Recovery key saved. Move the file somewhere safe.");
    }

    [RelayCommand]
    private async Task ContinueAsync()
    {
        if (!Confirmed) return;
        var availability = await main.Host.Device.GetAvailabilityAsync();
        if (availability == DeviceAvailability.Available)
            main.GoTo(new HelloSetupViewModel(main, session));
        else
            main.EnterWorkspace(session, firstRun: true);
    }
}

public sealed partial class HelloSetupViewModel(MainWindowViewModel main, WorkspaceSession session) : ViewModelBase
{
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    [RelayCommand]
    private async Task EnableAsync()
    {
        Error = null;
        IsBusy = true;
        try
        {
            await session.EnableDeviceUnlockAsync(main.Host.Device);
            main.ShowToast("Windows Hello is set up for this workspace.");
            main.EnterWorkspace(session, firstRun: true);
        }
        catch (DeviceKeyProtectorException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            main.Host.Log.Error("hello.enroll.failed", ex);
            Error = "Windows Hello could not be set up. You can try again later from Settings → Security.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Skip() => main.EnterWorkspace(session, firstRun: true);
}

public sealed partial class LockViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _main;
    private int _failures;

    public LockViewModel(MainWindowViewModel main, IReadOnlyList<WorkspaceSummary> workspaces, Guid? preferred)
    {
        _main = main;
        Workspaces = workspaces;
        Selected = workspaces.FirstOrDefault(w => w.Id == preferred) ?? workspaces.FirstOrDefault(w => !w.IsDemo) ?? workspaces[0];
        _ = RefreshDeviceAsync();
    }

    public IReadOnlyList<WorkspaceSummary> Workspaces { get; }
    public bool HasMultiple => Workspaces.Count > 1;
    public string AppName => Brand.AppName;
    public string CreatorLine => Brand.CreatorLine;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDevice))] public partial WorkspaceSummary Selected { get; set; }
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDevice))] public partial bool DeviceAvailable { get; set; }

    public bool ShowDevice => DeviceAvailable && Selected.DeviceUnlockEnabled;
    public string DeviceName => _main.Host.Device.DisplayName;

    private async Task RefreshDeviceAsync()
    {
        try { DeviceAvailable = await _main.Host.Device.GetAvailabilityAsync() == DeviceAvailability.Available; }
        catch (Exception) { DeviceAvailable = false; }
    }

    [RelayCommand]
    private Task UnlockAsync() => UnlockCoreAsync(UnlockMethod.Password, Password);

    [RelayCommand]
    private Task UnlockWithDeviceAsync() => UnlockCoreAsync(UnlockMethod.Device, null);

    private async Task UnlockCoreAsync(UnlockMethod method, string? secret)
    {
        if (IsBusy) return;
        if (method == UnlockMethod.Password && string.IsNullOrEmpty(secret)) { Error = "Enter your password."; return; }
        Error = null;
        IsBusy = true;
        try
        {
            if (_failures >= 3) await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, _failures - 2))));
            var session = await _main.Host.Store.UnlockAsync(Selected.Id, method, secret);
            Password = "";
            _failures = 0;
            if (session.StartupIntegrity is { Healthy: false })
            {
                session.Dispose();
                _main.GoTo(new RecoveryUnlockViewModel(_main, Selected, integrityProblem: true));
                return;
            }
            _main.EnterWorkspace(session, firstRun: false);
        }
        catch (UnlockFailedException ex)
        {
            if (method == UnlockMethod.Password) _failures++;
            Error = ex.Message;
        }
        catch (Infrastructure.Persistence.NewerSchemaException ex) { Error = ex.Message; }
        catch (Infrastructure.Persistence.MigrationFailedException ex)
        {
            Error = ex.Message + " Open Recovery to restore the automatic checkpoint.";
        }
        catch (Exception ex)
        {
            _main.Host.Log.Error("workspace.unlock.error", ex);
            Error = "The workspace could not be opened. Use Recovery to check it or restore a checkpoint.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void UseRecoveryKey() => _main.GoTo(new RecoveryUnlockViewModel(_main, Selected, integrityProblem: false));

    [RelayCommand]
    private void CreateNew() => _main.GoTo(new CreateWorkspaceViewModel(_main, isDemo: false));

    [RelayCommand]
    private void OpenDemo() => _main.GoTo(new DemoWorkspaceViewModel(_main));

    [RelayCommand]
    private void RestoreBackup() => _main.GoTo(new RestoreBackupViewModel(_main));
}

/// <summary>Forgotten-password and damaged-workspace path. Uses the recovery key (or password) without vendor involvement.</summary>
public sealed partial class RecoveryUnlockViewModel(MainWindowViewModel main, WorkspaceSummary workspace, bool integrityProblem) : ViewModelBase
{
    public WorkspaceSummary Workspace { get; } = workspace;
    public bool IntegrityProblem { get; } = integrityProblem;

    [ObservableProperty] public partial string RecoveryKey { get; set; } = "";
    [ObservableProperty] public partial string NewPassword { get; set; } = "";
    [ObservableProperty] public partial string Confirm { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial IReadOnlyList<RecoveryCheckpoint> Checkpoints { get; set; } = [];
    [ObservableProperty] public partial RecoveryCheckpoint? SelectedCheckpoint { get; set; }
    [ObservableProperty] public partial bool UsePassword { get; set; }

    public void Load() => Checkpoints = main.Host.Recovery.ListCheckpoints(Workspace.Id);

    [RelayCommand]
    private void Back() => main.GoToStart(Workspace.Id);

    [RelayCommand]
    private async Task ResetPasswordAsync()
    {
        Error = null;
        if (NewPassword.Length < PasswordPolicy.MinimumLength) { Error = $"Use at least {PasswordPolicy.MinimumLength} characters for the new password."; return; }
        if (NewPassword != Confirm) { Error = "The new passwords do not match."; return; }
        IsBusy = true;
        try
        {
            var session = await main.Host.Store.UnlockAsync(Workspace.Id, UnlockMethod.RecoveryKey, RecoveryKey);
            session.ChangePassword(NewPassword);
            RecoveryKey = NewPassword = Confirm = "";
            main.ShowToast("Password reset. Your recovery key still works.");
            main.EnterWorkspace(session, firstRun: false);
        }
        catch (UnlockFailedException ex) { Error = ex.Message; }
        catch (WorkspaceException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            main.Host.Log.Error("recovery.reset.failed", ex);
            Error = "The workspace could not be opened with this recovery key.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreCheckpointAsync()
    {
        Error = null;
        if (SelectedCheckpoint is null) { Error = "Choose a checkpoint to restore."; return; }
        var secret = RecoveryKey;
        if (string.IsNullOrWhiteSpace(secret)) { Error = UsePassword ? "Enter your password." : "Enter your recovery key."; return; }
        IsBusy = true;
        try
        {
            var cp = SelectedCheckpoint;
            var method = UsePassword ? UnlockMethod.Password : UnlockMethod.RecoveryKey;
            await Task.Run(() =>
            {
                using var dek = main.Host.Recovery.UnwrapKey(Workspace.Id, method, secret);
                main.Host.Recovery.RestoreCheckpoint(Workspace.Id, dek, cp.Id);
            });
            main.ShowToast("Checkpoint restored. The replaced database was kept in the workspace's quarantine folder.");
            main.GoToStart(Workspace.Id);
        }
        catch (UnlockFailedException ex) { Error = ex.Message; }
        catch (WorkspaceException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            main.Host.Log.Error("recovery.restore.ui-failed", ex);
            Error = "The checkpoint could not be restored. Your existing workspace was left unchanged.";
        }
        finally { IsBusy = false; }
    }
}

public static class PasswordStrength
{
    /// <summary>Simple offline heuristic (length + character variety). 0 = weak … 4 = excellent.</summary>
    public static int Score(string p)
    {
        if (string.IsNullOrEmpty(p)) return 0;
        var variety = new[] { p.Any(char.IsLower), p.Any(char.IsUpper), p.Any(char.IsDigit), p.Any(c => !char.IsLetterOrDigit(c)) }.Count(x => x);
        var score = p.Length switch { < 12 => 0, < 16 => 1, < 20 => 2, < 28 => 3, _ => 4 };
        if (variety >= 3 && score < 4) score++;
        if (p.Distinct().Count() < 6) score = Math.Min(score, 1);
        return score;
    }

    public static string Label(int s) => s switch { 0 => "Too short", 1 => "Fair", 2 => "Good", 3 => "Strong", _ => "Excellent" };
}
