// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Security;
using BerthPaisa.Branding;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Workspaces;
#if WINDOWS
using BerthPaisa.Platform.Windows;
#endif

namespace BerthPaisa.App.Services;

/// <summary>Composition root. Created once per process; holds no financial data itself.</summary>
public sealed class AppHost
{
    public AppHost(string? dataRoot = null, IDeviceKeyProtector? device = null, Application.PublicData.IPublicDataProvider? publicProvider = null,
        Application.Investments.IMarketPriceProvider? marketPrices = null)
    {
        PublicProvider = publicProvider ?? new Infrastructure.PublicData.FredCsvProvider();
        MarketPrices = marketPrices ?? new Infrastructure.PublicData.StooqPriceProvider();
        DataRoot = dataRoot ?? Environment.GetEnvironmentVariable("BERTHPAISA_DATA_ROOT") ?? Brand.DefaultDataRoot;
        Directory.CreateDirectory(DataRoot);
        Log = new AppLog(Path.Combine(DataRoot, "logs"));
        PreferencesPath = Path.Combine(DataRoot, "preferences.json");
        Preferences = Preferences.Load(PreferencesPath);
        Device = device ?? DefaultDeviceProtector();
        Store = new WorkspaceStore(DataRoot, Device, Log);
        Recovery = new WorkspaceRecovery(Store, Log);
        Backups = new Infrastructure.Backup.BackupService(Store, Recovery, Log);
    }

    /// <summary>
    /// Windows: Windows Hello. Other platforms: none yet (password and recovery key only). A macOS Keychain/Touch ID protector
    /// can implement <see cref="IDeviceKeyProtector"/> later without changing the key file format.
    /// </summary>
    private static IDeviceKeyProtector DefaultDeviceProtector()
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return new WindowsHelloKeyProtector();
#endif
        return new NoDeviceKeyProtector();
    }

    public Infrastructure.Backup.BackupService Backups { get; }

    /// <summary>Created on demand so no network client exists unless the user checks for updates.</summary>
    public Func<Infrastructure.Updates.UpdateVerifier> UpdateVerifierFactory { get; set; } = () => new Infrastructure.Updates.UpdateVerifier();

    public string UpdatesDirectory => Path.Combine(DataRoot, "updates");

    public string DataRoot { get; }
    public AppLog Log { get; }
    public string PreferencesPath { get; }
    public Preferences Preferences { get; }
    public IDeviceKeyProtector Device { get; }
    public WorkspaceStore Store { get; }
    public WorkspaceRecovery Recovery { get; }
    public Application.PublicData.IPublicDataProvider PublicProvider { get; }
    /// <summary>Optional delayed quotes; used only when the workspace setting <c>MarketPricesEnabled</c> is on.</summary>
    public Application.Investments.IMarketPriceProvider MarketPrices { get; }

    /// <summary>Per-session scratch space for decrypted attachment previews; wiped on lock and exit.</summary>
    public string SessionTempRoot => Path.Combine(Path.GetTempPath(), "BerthPaisa-session-" + Environment.ProcessId);

    public void SavePreferences() => Preferences.Save(PreferencesPath);

    public void WipeSessionTemp()
    {
        try { if (Directory.Exists(SessionTempRoot)) Directory.Delete(SessionTempRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
