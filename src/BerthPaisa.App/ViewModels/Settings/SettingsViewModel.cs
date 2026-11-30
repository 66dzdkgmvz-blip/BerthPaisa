// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Settings;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Settings;

public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly WorkspaceContext _ctx;
    private bool _loading;

    public SettingsViewModel(WorkspaceContext ctx, string? section = null)
    {
        _ctx = ctx;
        Section = section ?? "appearance";
        var p = ctx.Host.Preferences;
        Theme = p.Theme;
        Accent = p.Accent;
        Density = p.Density;
        ExcludeFromCapture = p.ExcludeFromScreenCapture;
        Data = new DataSettingsViewModel(ctx);
        _ = RefreshAsync();
    }

    public DataSettingsViewModel Data { get; }

    public override string Title => "Settings";

    [ObservableProperty] public partial string Section { get; set; }

    // ---------- Appearance (device preferences) ----------
    [ObservableProperty] public partial string Theme { get; set; }
    [ObservableProperty] public partial string Accent { get; set; }
    [ObservableProperty] public partial string Density { get; set; }
    public IReadOnlyList<AccentOption> Accents { get; } = ThemeService.Accents.Select(a => new AccentOption(a.Name, a.Hex)).ToList();

    partial void OnThemeChanged(string value) => ApplyAppearance();
    partial void OnAccentChanged(string value) => ApplyAppearance();
    partial void OnDensityChanged(string value) => ApplyAppearance();

    [RelayCommand] private void SetTheme(string t) => Theme = t;
    [RelayCommand] private void SetAccent(string hex) => Accent = hex;
    [RelayCommand] private void SetDensity(string d) => Density = d;
    [RelayCommand] private void ShowSection(string s) => Section = s;

    private void ApplyAppearance()
    {
        var p = _ctx.Host.Preferences;
        p.Theme = Theme; p.Accent = Accent; p.Density = Density;
        _ctx.Host.SavePreferences();
        ThemeService.Apply(p);
    }

    // ---------- Security (workspace settings) ----------
    [ObservableProperty] public partial int AutoLockMinutes { get; set; }
    [ObservableProperty] public partial bool LockOnMinimize { get; set; }
    [ObservableProperty] public partial bool LockOnFocusLoss { get; set; }
    [ObservableProperty] public partial bool ExcludeFromCapture { get; set; }
    [ObservableProperty] public partial bool DeviceUnlockEnabled { get; set; }
    [ObservableProperty] public partial string DeviceStatus { get; set; } = "Checking…";
    [ObservableProperty] public partial bool DeviceAvailable { get; set; }
    public int[] AutoLockChoices { get; } = [0, 1, 2, 5, 10, 15, 30, 60];
    public string DeviceName => _ctx.Host.Device.DisplayName;

    partial void OnAutoLockMinutesChanged(int value) => _ = SaveSecurityAsync();
    partial void OnLockOnMinimizeChanged(bool value) => _ = SaveSecurityAsync();
    partial void OnLockOnFocusLossChanged(bool value) => _ = SaveSecurityAsync();
    partial void OnExcludeFromCaptureChanged(bool value)
    {
        _ctx.Host.Preferences.ExcludeFromScreenCapture = value;
        _ctx.Host.SavePreferences();
        _ctx.Main.Desktop.SetScreenCaptureExclusion(value);
    }

    private async Task SaveSecurityAsync()
    {
        if (_loading) return;
        var s = await _ctx.Settings.LoadAsync();
        s = s with { AutoLockMinutes = AutoLockMinutes, LockOnMinimize = LockOnMinimize, LockOnFocusLoss = LockOnFocusLoss };
        await _ctx.Settings.SaveAsync(s);
        _ctx.ApplySettings(s);
    }

    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        var dlg = new ChangePasswordDialog(_ctx.Session);
        if (await _ctx.Main.ShowDialogAsync(dlg)) _ctx.Main.ShowToast("Password changed.");
    }

    [RelayCommand]
    private async Task RegenerateRecoveryKeyAsync()
    {
        var confirm = new ConfirmDialog("Create a new recovery key?",
            "Your current recovery key will stop working immediately. Backups you already made keep their own backup password and are not affected.",
            "Create new key", destructive: true);
        if (!await _ctx.Main.ShowDialogAsync(confirm)) return;
        var key = await Task.Run(_ctx.Session.RegenerateRecoveryKey);
        await _ctx.Main.ShowDialogAsync(new ShowRecoveryKeyDialog(_ctx.Main, key));
    }

    [RelayCommand]
    private async Task ToggleDeviceUnlockAsync()
    {
        try
        {
            if (DeviceUnlockEnabled)
            {
                await _ctx.Session.DisableDeviceUnlockAsync(_ctx.Host.Device);
                _ctx.Main.ShowToast($"{DeviceName} unlock turned off.");
            }
            else
            {
                await _ctx.Session.EnableDeviceUnlockAsync(_ctx.Host.Device);
                _ctx.Main.ShowToast($"{DeviceName} unlock is on for this workspace.");
            }
        }
        catch (DeviceKeyProtectorException ex) { _ctx.Main.ShowToast(ex.Message); }
        catch (Exception ex)
        {
            _ctx.Host.Log.Error("settings.device.toggle.failed", ex);
            _ctx.Main.ShowToast($"{DeviceName} could not be changed.");
        }
        DeviceUnlockEnabled = _ctx.Session.Summary.DeviceUnlockEnabled;
    }

    // ---------- Recovery ----------
    [ObservableProperty] public partial IReadOnlyList<CheckpointRow> Checkpoints { get; set; } = [];
    [ObservableProperty] public partial string? IntegrityResult { get; set; }
    [ObservableProperty] public partial bool IntegrityHealthy { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> RecoveryHistory { get; set; } = [];
    [ObservableProperty] public partial int CheckpointRetention { get; set; }

    partial void OnCheckpointRetentionChanged(int value)
    {
        if (_loading) return;
        _ = Task.Run(async () =>
        {
            var s = await _ctx.Settings.LoadAsync();
            await _ctx.Settings.SaveAsync(s with { CheckpointRetention = value });
        });
        _ctx.Session.Checkpoints.Retention = Math.Max(1, value);
    }

    [RelayCommand]
    private async Task CheckIntegrityAsync()
    {
        IntegrityResult = "Checking…";
        var r = await _ctx.Session.CheckIntegrityAsync(quick: false);
        var findings = await LedgerIntegrity.RunAsync(_ctx.Session);
        IntegrityHealthy = r.Healthy && findings.Count == 0;
        IntegrityResult = !r.Healthy
            ? $"{r.Problems.Count} database problem(s) found. Create a backup now and consider restoring a checkpoint."
            : findings.Count > 0
                ? "The database is intact, but some records are inconsistent: " + string.Join("; ", findings.Select(f => $"{f.Description} ({f.Count})")) + "."
                : $"No problems found. Every page decrypted and authenticated; transfers, splits, reimbursements and documents are consistent. Schema version {r.SchemaVersion}. Checked {DateTime.Now:t}.";
    }

    [RelayCommand]
    private async Task CreateCheckpointAsync()
    {
        try
        {
            var cp = await _ctx.Session.CreateCheckpointAsync("manual");
            _ctx.Main.ShowToast(cp.Verified ? "Checkpoint created and verified." : "Checkpoint created but did not verify.");
            LoadRecovery();
        }
        catch (Exception ex)
        {
            _ctx.Host.Log.Error("checkpoint.create.failed", ex);
            _ctx.Main.ShowToast("The checkpoint could not be created.");
        }
    }

    [RelayCommand]
    private async Task RestoreCheckpointAsync(CheckpointRow row)
    {
        var ok = await _ctx.Main.ShowDialogAsync(new ConfirmDialog("Restore this checkpoint?",
            $"The workspace will be locked and replaced with the checkpoint from {row.When}. Changes made after it will no longer be visible. " +
            "The current database is kept in the workspace's quarantine folder, not deleted.",
            "Lock and restore", destructive: true));
        if (!ok) return;
        var id = _ctx.Session.Summary.Id;
        var summary = _ctx.Session.Summary;
        _ctx.Main.Lock("restore");
        var vm = new Start.RecoveryUnlockViewModel(_ctx.Main, summary, integrityProblem: false) { UsePassword = true };
        vm.Load();
        vm.SelectedCheckpoint = vm.Checkpoints.FirstOrDefault(c => c.Id == row.Id);
        _ctx.Main.GoTo(vm);
        _ = id;
    }

    private void LoadRecovery()
    {
        Checkpoints = _ctx.Session.Checkpoints.List()
            .Select(c => new CheckpointRow(c.Id, c.CreatedUtc.LocalDateTime.ToString("MMM d, yyyy h:mm tt"), Describe(c.Reason), c.Verified, $"{c.SizeBytes / 1024.0:N0} KB"))
            .ToList();
        RecoveryHistory = _ctx.Host.Recovery.History(_ctx.Session.Summary.Id).Take(30).ToList();
    }

    private static string Describe(string reason) => reason switch
    {
        "manual" => "Created manually",
        "restore" => "Before restore",
        _ when reason.StartsWith("pre-migration", StringComparison.Ordinal) => "Before upgrade",
        _ when reason.StartsWith("pre-import", StringComparison.Ordinal) => "Before import",
        _ when reason.StartsWith("pre-restore", StringComparison.Ordinal) => "Before backup restore",
        _ => reason,
    };

    // ---------- About ----------
    public string AppName => Brand.AppName;
    public string Version => Brand.Version;
    public string CreatorLine => Brand.CreatorLine;
    public string Copyright => Brand.CopyrightNotice;
    public string DataLocation => _ctx.Host.DataRoot;
    public string WorkspaceLocation => _ctx.Session.Paths.Root;

    [RelayCommand]
    private void OpenDataFolder() => _ctx.Main.Desktop.OpenWithShell(_ctx.Host.DataRoot);

    [RelayCommand]
    private void OpenNotices() => _ctx.Main.Desktop.OpenWithShell(Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt"));

    protected override async Task LoadAsync()
    {
        _loading = true;
        try
        {
            var s = await _ctx.Settings.LoadAsync();
            AutoLockMinutes = s.AutoLockMinutes;
            LockOnMinimize = s.LockOnMinimize;
            LockOnFocusLoss = s.LockOnFocusLoss;
            CheckpointRetention = s.CheckpointRetention;
            DeviceUnlockEnabled = _ctx.Session.Summary.DeviceUnlockEnabled;
            var availability = await _ctx.Host.Device.GetAvailabilityAsync();
            DeviceAvailable = availability == DeviceAvailability.Available;
            DeviceStatus = availability switch
            {
                DeviceAvailability.Available => DeviceUnlockEnabled ? "On for this workspace" : "Available on this device",
                DeviceAvailability.NotConfigured => "Not set up in Windows. Set up a PIN, face or fingerprint in Windows Settings → Accounts → Sign-in options.",
                _ => "Not supported on this device",
            };
            LoadRecovery();
            LoadBackupState();
            await Data.LoadAsync();
        }
        finally { _loading = false; }
    }
}

public sealed record AccentOption(string Name, string Hex);
public sealed record CheckpointRow(string Id, string When, string Reason, bool Verified, string Size);

public sealed partial class ChangePasswordDialog(WorkspaceSession session) : DialogViewModel
{
    public override string Title => "Change password";
    [ObservableProperty] public partial string NewPassword { get; set; } = "";
    [ObservableProperty] public partial string Confirm { get; set; } = "";

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        if (NewPassword.Length < PasswordPolicy.MinimumLength) { Error = $"Use at least {PasswordPolicy.MinimumLength} characters."; return; }
        if (NewPassword != Confirm) { Error = "The passwords do not match."; return; }
        IsBusy = true;
        try
        {
            var p = NewPassword;
            await Task.Run(() => session.ChangePassword(p));
            NewPassword = Confirm = "";
            Close(true);
        }
        catch (WorkspaceException ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Cancel() => Close(false);
}

public sealed partial class ShowRecoveryKeyDialog(MainWindowViewModel main, string key) : DialogViewModel
{
    public override string Title => "Your new recovery key";
    public string RecoveryKey { get; } = key;

    [RelayCommand]
    private async Task CopyAsync()
    {
        await main.Desktop.CopyTextAsync(RecoveryKey);
        main.ShowToast("Copied. Store it somewhere safe, then clear your clipboard.");
    }

    [RelayCommand] private void Done() => Close(true);
}

public sealed partial class ConfirmDialog(string title, string message, string confirmText, bool destructive = false, string cancelText = "Cancel") : DialogViewModel
{
    public override string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;
    public string CancelText { get; } = cancelText;
    public bool Destructive { get; } = destructive;

    [RelayCommand] private void Confirm() => Close(true);
    [RelayCommand] private void Cancel() => Close(false);
}
