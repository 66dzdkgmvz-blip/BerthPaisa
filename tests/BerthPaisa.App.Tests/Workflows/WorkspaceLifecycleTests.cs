// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Headless.XUnit;
using BerthPaisa.App.ViewModels.Settings;
using BerthPaisa.App.ViewModels.Shell;
using BerthPaisa.App.ViewModels.Start;

namespace BerthPaisa.App.Tests.Workflows;

public class WorkspaceLifecycleTests
{
    internal const string Password = "a long and memorable passphrase";

    /// <summary>Drives the real first-run UI: welcome → create → recovery key confirmation → shell.</summary>
    internal static ShellViewModel CreateAndEnter(UiHarness h, bool screenshots = false)
    {
        var welcome = Assert.IsType<WelcomeViewModel>(h.Vm.Current);
        if (screenshots) h.Screenshot("01-welcome");
        welcome.CreateCommand.Execute(null);

        var create = Assert.IsType<CreateWorkspaceViewModel>(h.Vm.Current);
        create.Name = "Household";
        create.Password = Password;
        create.Confirm = Password;
        if (screenshots) h.Screenshot("02-create-workspace");
        create.CreateCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is RecoveryKeyViewModel, what: "recovery key screen");

        var rk = (RecoveryKeyViewModel)h.Vm.Current;
        Assert.False(rk.Confirmed);
        rk.ConfirmText = rk.ExpectedConfirmation.ToLowerInvariant();
        Assert.True(rk.Confirmed);
        if (screenshots) h.Screenshot("03-recovery-key");
        rk.ContinueCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is ShellViewModel, what: "shell");
        return (ShellViewModel)h.Vm.Current;
    }

    [AvaloniaFact]
    public void Create_lock_and_unlock_workspace()
    {
        using var h = new UiHarness();
        var shell = CreateAndEnter(h, screenshots: true);
        Assert.True(h.Vm.IsUnlocked);
        UiHarness.WaitUntil(() => shell.CurrentPage is not null, what: "first page");
        h.Screenshot("04-shell");

        // Lock: everything financial is torn down and the lock screen is shown.
        h.Vm.Lock();
        Assert.False(h.Vm.IsUnlocked);
        Assert.Null(shell.CurrentPage);
        var lockVm = Assert.IsType<LockViewModel>(h.Vm.Current);
        h.Screenshot("05-lock");

        lockVm.Password = "wrong password!!";
        lockVm.UnlockCommand.Execute(null);
        UiHarness.WaitUntil(() => lockVm.Error is not null && !lockVm.IsBusy, what: "wrong password error");
        Assert.Equal("The password is incorrect.", lockVm.Error);
        Assert.False(h.Vm.IsUnlocked);

        lockVm.Password = Password;
        lockVm.UnlockCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is ShellViewModel, what: "unlocked shell");
        Assert.True(h.Vm.IsUnlocked);
    }

    [AvaloniaFact]
    public void Settings_screens_render_in_light_and_dark()
    {
        using var h = new UiHarness();
        var shell = CreateAndEnter(h);
        shell.Navigate("settings");
        UiHarness.WaitUntil(() => shell.CurrentPage is SettingsViewModel { IsLoading: false }, what: "settings");
        var settings = (SettingsViewModel)shell.CurrentPage!;
        h.Screenshot("10-settings-appearance-light");
        settings.ShowSectionCommand.Execute("security");
        h.Screenshot("11-settings-security");
        settings.ShowSectionCommand.Execute("recovery");
        settings.CreateCheckpointCommand.Execute(null);
        UiHarness.WaitUntil(() => settings.Checkpoints.Count == 1, what: "checkpoint");
        settings.CheckIntegrityCommand.Execute(null);
        UiHarness.WaitUntil(() => settings.IntegrityHealthy, what: "integrity");
        h.Screenshot("12-settings-recovery");
        settings.ShowSectionCommand.Execute("about");
        h.Screenshot("13-settings-about");
        settings.SetThemeCommand.Execute("dark");
        settings.ShowSectionCommand.Execute("appearance");
        h.Screenshot("14-settings-appearance-dark");
        settings.SetThemeCommand.Execute("light");
    }

    [AvaloniaFact]
    public void Recovery_key_resets_forgotten_password()
    {
        using var h = new UiHarness();
        CreateAndEnter(h);
        // Capture the recovery key by regenerating it through the settings flow's session API.
        var key = h.Vm.Session!.RegenerateRecoveryKey();
        h.Vm.Lock();
        var lockVm = Assert.IsType<LockViewModel>(h.Vm.Current);
        lockVm.UseRecoveryKeyCommand.Execute(null);
        var rec = Assert.IsType<RecoveryUnlockViewModel>(h.Vm.Current);
        h.Screenshot("06-recovery");
        rec.RecoveryKey = key;
        rec.NewPassword = rec.Confirm = "a different long passphrase";
        rec.ResetPasswordCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is ShellViewModel, what: "shell after reset");

        h.Vm.Lock();
        lockVm = Assert.IsType<LockViewModel>(h.Vm.Current);
        lockVm.Password = "a different long passphrase";
        lockVm.UnlockCommand.Execute(null);
        UiHarness.WaitUntil(() => h.Vm.Current is ShellViewModel, what: "shell with new password");
    }
}
