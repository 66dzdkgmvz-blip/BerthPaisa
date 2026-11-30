// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Backup;
using BerthPaisa.Infrastructure.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BerthPaisa.App.ViewModels.Start;

/// <summary>
/// Restoring a backup on this device as a workspace (for example after moving to a new computer): choose the file, enter its
/// backup password, review what it contains, then set a new workspace password. A new recovery key is issued and must be recorded.
/// </summary>
public sealed partial class RestoreBackupViewModel(MainWindowViewModel main) : ViewModelBase, IReleasable
{
    private BackupService.StagedBackup? _staged;
    private string? _path;

    [ObservableProperty] public partial string Step { get; set; } = "file";
    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string BackupPassword { get; set; } = "";
    [ObservableProperty] public partial string NewPassword { get; set; } = "";
    [ObservableProperty] public partial string Confirm { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";
    public int MinimumLength => PasswordPolicy.MinimumLength;

    [RelayCommand]
    private void Back()
    {
        Release();
        main.GoToStart();
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var path = await main.Desktop.PickOpenFileAsync("Choose a BerthPaisa backup", new FileType("BerthPaisa backup", "*" + BackupService.Extension));
        if (path is null) return;
        _path = path;
        FileName = Path.GetFileName(path);
        Error = null;
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        Error = null;
        if (_path is null) { Error = "Choose the backup file first."; return; }
        if (BackupPassword.Length == 0) { Error = "Enter the backup password."; return; }
        IsBusy = true;
        try
        {
            _staged?.Dispose();
            _staged = await main.Host.Backups.OpenAsync(_path, BackupPassword);
            BackupPassword = "";
            var i = _staged.Info;
            Summary = $"“{i.WorkspaceName}”, backed up {i.CreatedUtc.LocalDateTime:MMM d, yyyy h:mm tt} by version {i.AppVersion}: {i.AccountCount} account(s), {i.TransactionCount:N0} transaction(s), {i.AttachmentCount} document(s). Verified: every part of the file is intact.";
            if (i.ExistsOnThisDevice)
            {
                Error = "This workspace is already on this computer. Unlock it and use Settings → Backup → Restore to replace it with the backup.";
                _staged.Dispose();
                _staged = null;
                return;
            }
            Step = "password";
        }
        catch (BackupIntegrityException ex) { Error = ex.Message; }
        catch (WorkspaceException ex) { Error = ex.Message; }
        catch (IOException) { Error = "The file couldn't be read."; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        Error = null;
        if (_staged is null) return;
        if (NewPassword.Length < PasswordPolicy.MinimumLength) { Error = $"Use at least {PasswordPolicy.MinimumLength} characters."; return; }
        if (NewPassword != Confirm) { Error = "The passwords do not match."; return; }
        IsBusy = true;
        try
        {
            var staged = _staged;
            var password = NewPassword;
            var created = await Task.Run(() => main.Host.Backups.RestoreAsNew(staged, password));
            _staged.Dispose();
            _staged = null;
            var session = await main.Host.Store.UnlockAsync(created.Workspace.Id, UnlockMethod.Password, password);
            NewPassword = Confirm = "";
            main.GoTo(new RecoveryKeyViewModel(main, session, created.RecoveryKey));
        }
        catch (WorkspaceException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            main.Host.Log.Error("backup.restore-new.failed", ex);
            Error = "The backup could not be restored. Nothing was added to this computer.";
        }
        finally { IsBusy = false; }
    }

    public void Release()
    {
        _staged?.Dispose();
        _staged = null;
        BackupPassword = NewPassword = Confirm = "";
    }
}
