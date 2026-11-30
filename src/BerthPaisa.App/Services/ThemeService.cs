// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace BerthPaisa.App.Services;

public static class ThemeService
{
    public static readonly (string Name, string Hex)[] Accents =
    [
        ("Blue", "#0A72E8"), ("Indigo", "#4F5BD5"), ("Teal", "#0E8A8A"), ("Green", "#1E8E4E"),
        ("Orange", "#D9640B"), ("Rose", "#C93A6B"), ("Graphite", "#5B5B63"),
    ];

    public static void Apply(Preferences prefs)
    {
        var app = Avalonia.Application.Current;
        if (app is null) return;

        app.RequestedThemeVariant = prefs.Theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        var accent = Color.TryParse(prefs.Accent, out var c) ? c : Color.Parse("#0A72E8");
        app.Resources["Bp.Accent"] = new SolidColorBrush(accent);
        app.Resources["Bp.Accent.Soft"] = new SolidColorBrush(Color.FromArgb(0x24, accent.R, accent.G, accent.B));
        app.Resources["Bp.Tabular"] = new FontFeatureCollection { FontFeature.Parse("tnum") };

        var fluent = app.Styles.OfType<FluentTheme>().FirstOrDefault();
        if (fluent is not null)
        {
            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                if (!fluent.Palettes.TryGetValue(variant, out var palette))
                    fluent.Palettes[variant] = palette = new ColorPaletteResources();
                palette.Accent = accent;
            }
            fluent.DensityStyle = prefs.Density == "compact" ? DensityStyle.Compact : DensityStyle.Normal;
        }
        app.Resources["Bp.RowHeight"] = prefs.Density == "compact" ? 32.0 : 40.0;
        app.Resources["Bp.PagePadding"] = prefs.Density == "compact" ? new Thickness(22, 16) : new Thickness(32, 24);
    }
}
