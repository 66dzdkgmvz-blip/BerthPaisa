// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BerthPaisa.App.Services;
using BerthPaisa.App.ViewModels;
using BerthPaisa.App.Views;

namespace BerthPaisa.App;

public sealed class App : Avalonia.Application
{
    /// <summary>Overridable for tests (isolated data root, fake device protector).</summary>
    public static Func<AppHost> HostFactory { get; set; } = () => new AppHost();

    public AppHost? Host { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        DataTemplates.Add(new ViewLocator());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Only a real desktop lifetime touches the data root. Headless test hosts build their own AppHost.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Host = HostFactory();
            ThemeService.Apply(Host.Preferences);
            Host.Log.Info("app.started", ("version", Branding.Brand.Version));
            var window = new MainWindow();
            var vm = new MainWindowViewModel(Host, window);
            window.DataContext = vm;
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                vm.Lock("exit");
                Host.WipeSessionTemp();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
