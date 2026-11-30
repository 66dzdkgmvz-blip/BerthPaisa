// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Controls;
using Avalonia.Interactivity;
using BerthPaisa.App.ViewModels.Start;

namespace BerthPaisa.App.Views.Start;

public partial class WelcomeView : UserControl { public WelcomeView() => InitializeComponent(); }
public partial class CreateWorkspaceView : UserControl { public CreateWorkspaceView() => InitializeComponent(); }
public partial class RecoveryKeyView : UserControl { public RecoveryKeyView() => InitializeComponent(); }
public partial class HelloSetupView : UserControl { public HelloSetupView() => InitializeComponent(); }
public partial class DemoWorkspaceView : UserControl { public DemoWorkspaceView() => InitializeComponent(); }
public partial class RestoreBackupView : UserControl { public RestoreBackupView() => InitializeComponent(); }

public partial class LockView : UserControl
{
    public LockView() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        PasswordInput.Focus();
    }
}

public partial class RecoveryUnlockView : UserControl
{
    public RecoveryUnlockView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RecoveryUnlockViewModel vm && vm.Checkpoints.Count == 0) vm.Load();
    }
}
