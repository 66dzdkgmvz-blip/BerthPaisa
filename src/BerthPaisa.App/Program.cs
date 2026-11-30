// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Runtime.InteropServices;
using Avalonia;
using BerthPaisa.Branding;

namespace BerthPaisa.App;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Must run first: during install, update and uninstall Velopack starts the app with hook arguments and exits here.
        Velopack.VelopackApp.Build().Run();

        if (args.Length == 3 && args[0] == "--self-test") return Services.SelfTest.Run(args[1], args[2]);

        // One instance per Windows user: two processes writing the same workspace would only contend for locks.
        using var mutex = new Mutex(initiallyOwned: true, $"Local\\{Brand.PackageId}.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            if (OperatingSystem.IsWindows())
                MessageBoxW(0, $"{Brand.AppName} is already open.", Brand.AppName, 0x40);
            return 0;
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hWnd, string text, string caption, uint type);
}
