// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels;
using BerthPaisa.Branding;

namespace BerthPaisa.App.Views;

public sealed partial class MainWindow : Window, IDesktopServices
{
    private AutoLockMonitor? _autoLock;

    internal AutoLockMonitor? AutoLock => _autoLock;

    public MainWindow()
    {
        InitializeComponent();
        Title = Brand.AppName;
        Opened += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                _autoLock = new AutoLockMonitor(this, vm);
                SetScreenCaptureExclusion(vm.Host.Preferences.ExcludeFromScreenCapture);
            }
        };
        KeyDown += OnGlobalKeyDown;
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Escape && vm.Dialog is not null)
        {
            vm.Dialog.Close(false);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == ViewModels.Shell.ShellViewModel.CommandModifier && e.Key == Key.L && vm.IsUnlocked)
        {
            vm.Lock();
            e.Handled = true;
            return;
        }
        if (vm.Current is ViewModels.Shell.ShellViewModel shell && vm.Dialog is null)
            shell.HandleShortcut(e);
    }

    public async Task CopyTextAsync(string text)
    {
        if (Clipboard is { } cb) await cb.SetTextAsync(text);
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, params FileType[] types)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = types.Select(t => new FilePickerFileType(t.Name) { Patterns = t.Patterns }).ToList(),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickOpenFileAsync(string title, params FileType[] types)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = types.Select(t => new FilePickerFileType(t.Name) { Patterns = t.Patterns }).ToList(),
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public void SetScreenCaptureExclusion(bool exclude)
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = TryGetPlatformHandle();
        if (handle is null) return;
        const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
        SetWindowDisplayAffinity(handle.Handle, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
    }

    public void OpenWithShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { /* nothing sensible to do; the user can open the folder manually */ }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
}
