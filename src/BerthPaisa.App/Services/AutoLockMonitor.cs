// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BerthPaisa.App.ViewModels;
using BerthPaisa.App.ViewModels.Shell;

namespace BerthPaisa.App.Services;

/// <summary>
/// Locks the workspace after inactivity, on minimise, or on focus loss, according to the workspace settings.
/// Activity = keyboard or pointer input anywhere in the window (including already-handled events).
/// </summary>
public sealed class AutoLockMonitor
{
    private readonly Window _window;
    private readonly MainWindowViewModel _vm;
    private readonly DispatcherTimer _timer;
    private DateTime _lastActivity = DateTime.UtcNow;

    public AutoLockMonitor(Window window, MainWindowViewModel vm)
    {
        _window = window;
        _vm = vm;
        window.AddHandler(InputElement.KeyDownEvent, OnActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerMovedEvent, OnActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, OnActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerWheelChangedEvent, OnActivity, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty && _window.WindowState == WindowState.Minimized && Settings?.LockOnMinimize == true)
                LockNow("minimize");
        };
        window.Deactivated += (_, _) =>
        {
            if (Settings?.LockOnFocusLoss == true) LockNow("focus-loss");
        };
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => Tick(DateTime.UtcNow));
        _timer.Start();
    }

    private Application.Settings.WorkspaceSettings? Settings => (_vm.Current as ShellViewModel)?.Context.Current;

    private void OnActivity(object? sender, RoutedEventArgs e) => _lastActivity = DateTime.UtcNow;

    /// <summary>Locks when idle for the configured time. Called by the timer; tests pass a simulated clock.</summary>
    internal void Tick(DateTime utcNow)
    {
        var s = Settings;
        if (s is null || s.AutoLockMinutes <= 0 || !_vm.IsUnlocked) return;
        if (utcNow - _lastActivity >= TimeSpan.FromMinutes(s.AutoLockMinutes)) LockNow("inactivity");
    }

    private void LockNow(string reason)
    {
        if (!_vm.IsUnlocked) return;
        _vm.Lock(reason);
        _lastActivity = DateTime.UtcNow;
    }
}
