// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.App.Services;
using BerthPaisa.Application.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BerthPaisa.App.ViewModels.Start;

/// <summary>
/// Opens (creating on first use) the separate demo workspace. It is its own encrypted workspace folder,
/// never opened together with a real workspace and never included in real backups.
/// Because it holds only fictional data it is unlocked with a fixed internal passphrase.
/// </summary>
public sealed partial class DemoWorkspaceViewModel : ViewModelBase
{
    public const string DemoPassphrase = "berthpaisa-demo-workspace-fictional-data";
    private readonly MainWindowViewModel _main;

    public DemoWorkspaceViewModel(MainWindowViewModel main)
    {
        _main = main;
        _ = OpenAsync();
    }

    [ObservableProperty] public partial string Status { get; set; } = "Preparing the demo workspace…";
    [ObservableProperty] public partial string? Error { get; set; }

    private async Task OpenAsync()
    {
        // Let the caller finish showing this screen first. Unlocking an existing demo can complete synchronously, and
        // entering the workspace before GoTo(this) ran would be overwritten by this "Preparing" screen.
        await Task.Yield();
        try
        {
            var store = _main.Host.Store;
            var demo = store.List().FirstOrDefault(w => w.IsDemo);
            if (demo is not null)
            {
                // A demo whose sample data never finished (e.g. the app was closed while seeding) is rebuilt.
                using var check = await Task.Run(() => store.UnlockAsync(demo.Id, UnlockMethod.Password, DemoPassphrase));
                var seeded = await new Infrastructure.Persistence.Repositories.SettingsRepository(check).GetAsync(DemoSeeder.SeededKey);
                if (seeded is null)
                {
                    check.Dispose();
                    await Task.Run(() => store.Delete(demo.Id));
                    demo = null;
                }
            }
            var seed = false;
            if (demo is null)
            {
                demo = await Task.Run(() => store.Create("Demo workspace", DemoPassphrase, isDemo: true).Workspace);
                seed = true;
            }
            var session = await Task.Run(() => store.UnlockAsync(demo.Id, UnlockMethod.Password, DemoPassphrase));
            if (seed)
            {
                Status = "Adding fictional sample data…";
                await DemoSeeder.SeedAsync(session);
            }
            _main.EnterWorkspace(session, firstRun: false);
        }
        catch (Exception ex)
        {
            _main.Host.Log.Error("demo.open.failed", ex);
            Error = "The demo workspace could not be opened.";
        }
    }
}
