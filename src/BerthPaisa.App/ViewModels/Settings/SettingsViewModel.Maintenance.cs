// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.App.Services;
using BerthPaisa.Application.Notifications;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Backup;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Updates;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Settings;

public sealed partial class NotificationKindRowVm(string kind, string name, bool enabled, Func<NotificationKindRowVm, Task> save) : ObservableObject
{
    public string Kind { get; } = kind;
    public string Name { get; } = name;
    [ObservableProperty] public partial bool Enabled { get; set; } = enabled;
    partial void OnEnabledChanged(bool value) => _ = save(this);
}

/// <summary>Backup, restore, diagnostics, notifications and updates sections of Settings.</summary>
public sealed partial class SettingsViewModel
{
    // ---------- Backup ----------
    [ObservableProperty] public partial string LastBackupText { get; set; } = "";
    [ObservableProperty] public partial int BackupReminderDays { get; set; }
    [ObservableProperty] public partial string? BackupStatus { get; set; }
    [ObservableProperty] public partial bool BackupBusy { get; set; }
    public bool IsDemo => _ctx.IsDemo;

    partial void OnBackupReminderDaysChanged(int value)
    {
        if (_loading) return;
        _ = _ctx.UpdateSettingsAsync(s => s with { BackupReminderDays = Math.Clamp(value, 0, 365) });
    }

    private void LoadBackupState()
    {
        var s = _ctx.Current;
        BackupReminderDays = s.BackupReminderDays;
        LastBackupText = DateTimeOffset.TryParse(s.LastBackupUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? $"Last backup: {t.LocalDateTime:MMM d, yyyy h:mm tt}"
            : "No backup has been made from this workspace yet.";
        NotificationKindsList = NotificationKinds.All.Select(k => new NotificationKindRowVm(k.Kind, k.Name, NotificationKinds.Enabled(s, k.Kind), SaveNotificationKindAsync)).ToList();
        UpdateSource = _ctx.Host.Preferences.UpdateSourceUrl ?? "";
    }

    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        if (_ctx.IsDemo) { _ctx.Main.ShowToast("The demo workspace can't be backed up."); return; }
        var dlg = new BackupPasswordDialog();
        if (!await _ctx.Main.ShowDialogAsync(dlg)) return;
        var path = await _ctx.Main.Desktop.PickSaveFileAsync("Save backup", $"{SafeName(_ctx.Session.Summary.Name)} {DateTime.Now:yyyy-MM-dd}{BackupService.Extension}",
            new FileType("BerthPaisa backup", "*" + BackupService.Extension));
        if (path is null) return;
        BackupBusy = true;
        BackupStatus = "Creating and verifying the backup…";
        try
        {
            var result = await _ctx.Host.Backups.CreateAsync(_ctx.Session, path, dlg.Password, Brand.Version);
            dlg.Clear();
            await _ctx.UpdateSettingsAsync(s => s with { LastBackupUtc = DateTimeOffset.UtcNow.ToString("O") });
            LoadBackupState();
            BackupStatus = $"Backup saved and verified: {result.TransactionCount:N0} transaction(s), {result.AttachmentCount} document(s), {result.SizeBytes / 1024.0 / 1024.0:0.0} MB. " +
                           "Keep it somewhere other than this computer, and keep the backup password safe: without it the backup can't be opened.";
        }
        catch (WorkspaceException ex) { BackupStatus = ex.Message; }
        catch (Exception ex)
        {
            _ctx.Host.Log.Error("backup.create.failed", ex);
            BackupStatus = "The backup could not be created. Check the destination has space and is writable. Nothing was overwritten.";
        }
        finally { BackupBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        var path = await _ctx.Main.Desktop.PickOpenFileAsync("Choose a backup to restore", new FileType("BerthPaisa backup", "*" + BackupService.Extension));
        if (path is null) return;
        var dlg = new RestoreIntoWorkspaceDialog(_ctx.Session.Summary.Name);
        if (!await _ctx.Main.ShowDialogAsync(dlg)) return;
        BackupBusy = true;
        BackupStatus = "Opening and verifying the backup…";
        BackupService.StagedBackup? staged = null;
        try
        {
            staged = await _ctx.Host.Backups.OpenAsync(path, dlg.BackupPassword);
            var id = _ctx.Session.Summary.Id;
            if (staged.Info.WorkspaceId != id)
            {
                BackupStatus = $"That backup is of a different workspace (“{staged.Info.WorkspaceName}”). Lock, then use “Restore from a backup” on the unlock screen to add it as a separate workspace.";
                return;
            }
            var info = staged.Info;
            if (!await _ctx.Main.ShowDialogAsync(new ConfirmDialog("Replace this workspace with the backup?",
                    $"The backup from {info.CreatedUtc.LocalDateTime:MMM d, yyyy h:mm tt} has {info.TransactionCount:N0} transaction(s) and {info.AttachmentCount} document(s). " +
                    "Changes made since then will no longer be visible. The current data is kept in the workspace's quarantine folder and a checkpoint, not deleted. BerthPaisa will lock to do this.",
                    "Lock and replace", destructive: true)))
                return;
            var summary = _ctx.Session.Summary;
            var workspacePassword = dlg.WorkspacePassword;
            var main = _ctx.Main;
            var host = _ctx.Host;
            var stagedForRestore = staged;
            staged = null;   // ownership moves to the restore task
            main.Lock("restore-backup");
            try
            {
                await Task.Run(() =>
                {
                    using (stagedForRestore)
                    {
                        using var dek = host.Recovery.UnwrapKey(summary.Id, UnlockMethod.Password, workspacePassword);
                        host.Backups.ReplaceExisting(stagedForRestore, summary.Id, dek);
                    }
                });
                main.ShowToast("Backup restored. Unlock to continue. The replaced data was kept in quarantine.");
            }
            catch (UnlockFailedException) { main.ShowToast("The workspace password was wrong. Nothing was changed."); }
            catch (WorkspaceException ex) { main.ShowToast(ex.Message); }
            catch (Exception ex)
            {
                host.Log.Error("backup.restore.failed", ex);
                main.ShowToast("The restore failed and the workspace was left unchanged.");
            }
        }
        catch (BackupIntegrityException ex) { BackupStatus = ex.Message; }
        catch (WorkspaceException ex) { BackupStatus = ex.Message; }
        finally
        {
            staged?.Dispose();
            dlg.Clear();
            BackupBusy = false;
        }
    }

    private static string SafeName(string s) => new string(s.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim() is { Length: > 0 } n ? n : "BerthPaisa";

    // ---------- Diagnostics ----------

    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        var counts = await _ctx.Session.RunAsync(c => CheckpointStore.TableCounts(c));
        var integrity = await _ctx.Session.CheckIntegrityAsync(quick: true);
        var findings = await LedgerIntegrity.RunAsync(_ctx.Session);
        var entries = DiagnosticsExport.Build(Brand.Version, _ctx.Host.DataRoot, _ctx.Host.Store.List().Count, _ctx.Host.Log, integrity.SchemaVersion, counts, findings,
            _ctx.Host.Recovery.History(_ctx.Session.Summary.Id).Take(50).ToList());
        var dlg = new DiagnosticsPreviewDialog(entries);
        if (!await _ctx.Main.ShowDialogAsync(dlg)) return;
        var path = await _ctx.Main.Desktop.PickSaveFileAsync("Save diagnostics", $"BerthPaisa-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip", new FileType("Zip archive", "*.zip"));
        if (path is null) return;
        await Task.Run(() => DiagnosticsExport.Save(entries, path));
        _ctx.Main.ShowToast("Diagnostics saved. Nothing was sent anywhere.");
    }

    // ---------- Notifications ----------
    [ObservableProperty] public partial IReadOnlyList<NotificationKindRowVm> NotificationKindsList { get; set; } = [];

    private Task SaveNotificationKindAsync(NotificationKindRowVm row) =>
        _ctx.UpdateSettingsAsync(s => s with { NotificationKinds = new Dictionary<string, bool>(s.NotificationKinds) { [row.Kind] = row.Enabled } });

    [RelayCommand]
    private async Task ResetNotificationsAsync()
    {
        await _ctx.Notifications.State.ResetAsync();
        _ctx.NotifyDataChanged();
        _ctx.Main.ShowToast("Dismissed notifications will show again while they still apply.");
    }

    // ---------- Updates ----------
    [ObservableProperty] public partial string UpdateSource { get; set; } = "";
    [ObservableProperty] public partial string? UpdateStatus { get; set; }
    [ObservableProperty] public partial bool UpdateReady { get; set; }
    private UpdateManifest? _pendingUpdate;
    private string? _pendingPackage;

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        UpdateReady = false;
        _pendingUpdate = null;
        var text = UpdateSource.Trim();
        if (text.Length == 0) { UpdateStatus = "No update source is configured. BerthPaisa never checks for updates unless you add one."; return; }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) { UpdateStatus = "Enter an https:// address."; return; }
        _ctx.Host.Preferences.UpdateSourceUrl = text;
        _ctx.Host.SavePreferences();
        UpdateStatus = "Checking…";
        try
        {
            var verifier = _ctx.Host.UpdateVerifierFactory();
            var check = await verifier.CheckAsync(uri, Brand.Version, CancellationToken.None);
            UpdateStatus = check.Message + (check.Manifest?.Notes is { Length: > 0 } n && check.Available ? $" {n}" : "");
            if (!check.Available) return;
            UpdateStatus += " Downloading and verifying…";
            var dir = Path.Combine(_ctx.Host.UpdatesDirectory, check.Manifest!.Version);
            _pendingPackage = await verifier.DownloadAsync(check.Manifest, dir, CancellationToken.None);
            _pendingUpdate = check.Manifest;
            UpdateReady = true;
            UpdateStatus = $"Version {check.Manifest.Version} is downloaded and its signature and checksum are verified. Install when you're ready; BerthPaisa will lock and restart.";
        }
        catch (UpdateVerificationException ex) { UpdateStatus = ex.Message; }
        catch (HttpRequestException) { UpdateStatus = "The update source could not be reached."; }
        catch (TaskCanceledException) { UpdateStatus = "The update check timed out."; }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_pendingUpdate is null || _pendingPackage is null) return;
        if (!await _ctx.Main.ShowDialogAsync(new ConfirmDialog($"Install version {_pendingUpdate.Version}?",
                "BerthPaisa will lock, install the verified update and restart. Your data stays where it is; the first unlock after updating makes a checkpoint before any upgrade.", "Lock and install")))
            return;
        var pending = _pendingUpdate;
        var package = _pendingPackage;
        var main = _ctx.Main;
        main.Lock("update");
        var error = await UpdateInstaller.ApplyAsync(Path.GetDirectoryName(package)!, pending, package);
        if (error is not null) main.ShowToast(error);
    }
}

public sealed partial class BackupPasswordDialog : DialogViewModel
{
    public override string Title => "Back up this workspace";
    public string Explanation => "Choose a backup password. It protects the backup file and is separate from your workspace password, so the backup can be restored on another computer. " +
                                 "Write it down: without it the backup can't be opened, and there is no reset.";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Confirm { get; set; } = "";

    [RelayCommand]
    private void Save()
    {
        Error = null;
        try { BackupService.ValidatePassword(Password); }
        catch (WorkspaceException ex) { Error = ex.Message; return; }
        if (Password != Confirm) { Error = "The passwords do not match."; return; }
        Close(true);
    }

    public void Clear() => Password = Confirm = "";

    [RelayCommand] private void Cancel() { Clear(); Close(false); }
}

public sealed partial class RestoreIntoWorkspaceDialog(string workspaceName) : DialogViewModel
{
    public override string Title => "Restore from backup";
    public string Explanation => $"To replace “{workspaceName}” with a backup, enter the backup's password and, to confirm it's you, this workspace's current password.";
    [ObservableProperty] public partial string BackupPassword { get; set; } = "";
    [ObservableProperty] public partial string WorkspacePassword { get; set; } = "";

    [RelayCommand]
    private void Save()
    {
        if (BackupPassword.Length == 0 || WorkspacePassword.Length == 0) { Error = "Enter both passwords."; return; }
        Close(true);
    }

    public void Clear() => BackupPassword = WorkspacePassword = "";

    [RelayCommand] private void Cancel() { Clear(); Close(false); }
}

public sealed partial class DiagnosticsPreviewDialog(IReadOnlyList<DiagnosticsEntry> entries) : DialogViewModel
{
    public override string Title => "Diagnostics preview";
    public override double DialogWidth => 760;
    public string Explanation => "This is everything that will be saved: versions, record counts, integrity results and redacted logs. It contains no transactions, names, amounts or keys. Nothing is sent; you choose where the file goes.";
    public IReadOnlyList<DiagnosticsEntry> Entries { get; } = entries;
    [ObservableProperty] public partial DiagnosticsEntry? Selected { get; set; } = entries.FirstOrDefault();

    [RelayCommand] private void Save() => Close(true);
    [RelayCommand] private void Cancel() => Close(false);
}
