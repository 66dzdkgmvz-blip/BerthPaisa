// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.IO.Compression;
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Start;
using BerthPaisa.App.ViewModels.Transactions;
using BerthPaisa.Application.Notifications;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.App.Tests.Workflows;

public class RecoveryWorkflowTests
{
    private const string BackupPassword = "backup passphrase for the test";

    private static SettingsViewModel OpenSettings(ShellViewModel shell, string section)
    {
        shell.Navigate("settings", section);
        UiHarness.WaitUntil(() => shell.CurrentPage is SettingsViewModel { IsLoading: false }, what: "settings");
        return (SettingsViewModel)shell.CurrentPage!;
    }

    [AvaloniaFact]
    public void Backup_reminder_backup_restore_on_new_device_diagnostics_and_auto_lock()
    {
        var shared = Path.Combine(Path.GetTempPath(), "berthpaisa-ui-shared", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shared);
        var backup = Path.Combine(shared, "household.bpbackup");
        try
        {
            using (var h = new UiHarness())
            {
                var shell = WorkspaceLifecycleTests.CreateAndEnter(h);
                LedgerWorkflowTests.AddAccount(h, shell, "Checking", AccountType.Checking, "750");
                var me = shell.Context.PrimaryProfile;
                var checking = shell.Context.Store.AccountsAsync(ProfileScope.Single(me.Id));
                UiHarness.WaitUntil(() => checking.IsCompleted, what: "accounts");
                var save = shell.Context.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Result.Single().Id, Date = DateOnly.FromDateTime(DateTime.Today), Amount = -25m, Payee = "RESTORE-MARKER" });
                UiHarness.WaitUntil(() => save.IsCompleted, what: "transaction");
                shell.Context.NotifyDataChanged();

                // The backup reminder shows until a backup is made.
                UiHarness.WaitUntil(() => shell.TopBar!.Notifications.Any(n => n.Kind == NotificationKinds.Backup), what: "backup reminder");
                h.Screenshot("70-notifications");

                var settings = OpenSettings(shell, "backup");
                h.Desktop.NextSavePath = backup;
                settings.CreateBackupCommand.Execute(null);
                UiHarness.WaitUntil(() => h.Vm.Dialog is BackupPasswordDialog, what: "backup password dialog");
                var bp = (BackupPasswordDialog)h.Vm.Dialog!;
                bp.Password = "short";
                bp.Confirm = "short";
                bp.SaveCommand.Execute(null);
                Assert.NotNull(bp.Error);
                bp.Password = bp.Confirm = BackupPassword;
                bp.SaveCommand.Execute(null);
                UiHarness.WaitUntil(() => settings.BackupStatus?.StartsWith("Backup saved and verified", StringComparison.Ordinal) == true, timeoutMs: 60000, what: "backup created");
                Assert.True(File.Exists(backup));
                Assert.StartsWith("Last backup:", settings.LastBackupText);
                h.Screenshot("71-settings-backup");
                UiHarness.WaitUntil(() => !shell.TopBar!.Notifications.Any(n => n.Kind == NotificationKinds.Backup), what: "reminder cleared");

                // Diagnostics: previewed, then saved; no financial data inside.
                settings = OpenSettings(shell, "maintenance");
                var diag = Path.Combine(shared, "diag.zip");
                h.Desktop.NextSavePath = diag;
                settings.ExportDiagnosticsCommand.Execute(null);
                UiHarness.WaitUntil(() => h.Vm.Dialog is DiagnosticsPreviewDialog, what: "diagnostics preview");
                var dp = (DiagnosticsPreviewDialog)h.Vm.Dialog!;
                Assert.Contains(dp.Entries, e => e.Name == "integrity.txt" && e.Content == "No problems found.");
                h.Screenshot("72-diagnostics-preview");
                dp.SaveCommand.Execute(null);
                UiHarness.WaitUntil(() => File.Exists(diag), what: "diagnostics saved");
                using (var z = ZipFile.OpenRead(diag))
                    foreach (var e in z.Entries)
                    {
                        using var r = new StreamReader(e.Open());
                        Assert.DoesNotContain("RESTORE-MARKER", r.ReadToEnd());
                    }

                // Updates: nothing is configured, so nothing is contacted.
                settings.CheckForUpdatesCommand.Execute(null);
                UiHarness.WaitUntil(() => settings.UpdateStatus is not null, what: "update status");
                Assert.StartsWith("No update source is configured", settings.UpdateStatus);

                // Auto-lock after the configured idle time (simulated clock).
                var change = shell.Context.UpdateSettingsAsync(s => s with { AutoLockMinutes = 5 });
                UiHarness.WaitUntil(() => change.IsCompleted, what: "auto-lock setting");
                h.Window.AutoLock!.Tick(DateTime.UtcNow.AddMinutes(4));
                Assert.True(h.Vm.IsUnlocked);
                h.Window.AutoLock.Tick(DateTime.UtcNow.AddMinutes(6));
                Assert.False(h.Vm.IsUnlocked);
                Assert.IsType<LockViewModel>(h.Vm.Current);
            }

            // ---- A new computer: restore the backup from the first screen ----
            using (var h2 = new UiHarness())
            {
                var welcome = Assert.IsType<WelcomeViewModel>(h2.Vm.Current);
                welcome.RestoreBackupCommand.Execute(null);
                var rb = Assert.IsType<RestoreBackupViewModel>(h2.Vm.Current);
                h2.Desktop.NextOpenPath = backup;
                rb.ChooseFileCommand.Execute(null);
                UiHarness.WaitUntil(() => rb.FileName == "household.bpbackup", what: "file chosen");
                rb.BackupPassword = "not the backup password";
                rb.OpenCommand.Execute(null);
                UiHarness.WaitUntil(() => rb.Error is not null && !rb.IsBusy, timeoutMs: 60000, what: "wrong password error");
                Assert.Equal("file", rb.Step);
                rb.BackupPassword = BackupPassword;
                rb.OpenCommand.Execute(null);
                UiHarness.WaitUntil(() => rb.Step == "password", timeoutMs: 60000, what: "backup verified");
                Assert.Contains("1 transaction(s)", rb.Summary);
                h2.Screenshot("73-restore-backup");
                rb.NewPassword = rb.Confirm = "a password for this new computer";
                rb.RestoreCommand.Execute(null);
                UiHarness.WaitUntil(() => h2.Vm.Current is RecoveryKeyViewModel, timeoutMs: 60000, what: "new recovery key");
                var rk = (RecoveryKeyViewModel)h2.Vm.Current;
                rk.ConfirmText = rk.ExpectedConfirmation;
                rk.ContinueCommand.Execute(null);
                UiHarness.WaitUntil(() => h2.Vm.Current is ShellViewModel { IsReady: true }, what: "restored workspace open");
                var shell2 = (ShellViewModel)h2.Vm.Current;
                var tx = LedgerWorkflowTests.OpenTransactions(shell2, new TransactionsNavigation { Text = "RESTORE-MARKER" });
                UiHarness.WaitUntil(() => !tx.IsLoading && tx.TotalCount == 1, what: "restored transaction");
            }
        }
        finally
        {
            try { Directory.Delete(shared, recursive: true); } catch (IOException) { }
        }
    }
}
