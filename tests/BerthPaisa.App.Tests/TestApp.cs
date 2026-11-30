// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels;
using BerthPaisa.App.Views;
using BerthPaisa.Application.Security;

[assembly: AvaloniaTestApplication(typeof(BerthPaisa.App.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BerthPaisa.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Offline stand-in for FRED: returns a fixed observation per series and records what was requested.</summary>
public sealed class FakePublicProvider : Application.PublicData.IPublicDataProvider
{
    public List<string> Requested { get; } = [];
    public string ProviderId => "fake";
    public string DisplayName => "Test provider";

    public Task<Application.PublicData.PublicFetchResult> FetchAsync(Application.PublicData.PublicSeriesId series, CancellationToken ct)
    {
        Requested.Add(series.Code);
        var value = series.Code == "MORTGAGE30US" ? 6.25m : 7.5m;
        return Task.FromResult(new Application.PublicData.PublicFetchResult(
            [new Application.PublicData.PublicObservation(DateOnly.FromDateTime(DateTime.Today.AddDays(-3)), value)], "test://" + series.Code));
    }
}

/// <summary>Offline stand-in for the quote service: returns a fixed close per ticker and records what was requested.</summary>
public sealed class FakeMarketPrices : Application.Investments.IMarketPriceProvider
{
    public List<string> Requested { get; } = [];
    public Dictionary<string, decimal> Closes { get; } = new() { ["VTI"] = 250m };
    public string ProviderId => "fake-quotes";
    public string DisplayName => "Test quotes";

    public Task<(DateOnly Date, decimal Close, string SourceUrl)> LatestCloseAsync(Application.Investments.TickerSymbol ticker, CancellationToken ct)
    {
        Requested.Add(ticker.Value);
        if (!Closes.TryGetValue(ticker.Value, out var close)) throw new Application.PublicData.PublicDataException("No quote is available for this symbol.");
        return Task.FromResult((DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), close, "test://" + ticker.Value));
    }
}

/// <summary>An app instance wired to an isolated temporary data root.</summary>
public sealed class UiHarness : IDisposable
{
    public UiHarness(IDeviceKeyProtector? device = null, string theme = "light")
    {
        Root = Path.Combine(Path.GetTempPath(), "berthpaisa-ui-tests", Guid.NewGuid().ToString("N"));
        PublicProvider = new FakePublicProvider();
        MarketPrices = new FakeMarketPrices();
        Host = new AppHost(Root, device ?? new NoDeviceKeyProtector(), PublicProvider, MarketPrices);
        Host.Preferences.Theme = theme;
        ThemeService.Apply(Host.Preferences);
        Desktop = new NullDesktopServices();
        Window = new MainWindow { Width = 1280, Height = 820 };
        Vm = new MainWindowViewModel(Host, Desktop);
        Window.DataContext = Vm;
        Window.Show();
        Pump();
    }

    public string Root { get; }
    public FakePublicProvider PublicProvider { get; }
    public FakeMarketPrices MarketPrices { get; }
    public AppHost Host { get; }
    public NullDesktopServices Desktop { get; }
    public MainWindow Window { get; }
    public MainWindowViewModel Vm { get; }

    public static string ScreenshotDir
    {
        get
        {
            var d = Path.Combine(AppContext.BaseDirectory, "screenshots");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>Runs queued UI work and lets background tasks complete.</summary>
    public static void Pump(int rounds = 3)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits (pumping the dispatcher) until the condition holds; fails after the timeout.</summary>
    public static void WaitUntil(Func<bool> condition, int timeoutMs = 20000, string? what = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Timed out waiting for {what ?? "condition"}.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Pump();
    }

    public string Screenshot(string name)
    {
        Pump();
        var frame = Window.CaptureRenderedFrame();
        var path = Path.Combine(ScreenshotDir, name + ".png");
        frame?.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path;
    }

    public void Dispose()
    {
        Vm.Lock("test-end");
        Window.Close();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
