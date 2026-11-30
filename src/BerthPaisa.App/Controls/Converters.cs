// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace BerthPaisa.App.Controls;

/// <summary>Looks up an application resource by key (used for icon names held in view models).</summary>
public sealed class ResourceLookupConverter : IValueConverter
{
    public static readonly ResourceLookupConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Avalonia.Application.Current!.TryGetResource(key, Avalonia.Application.Current.ActualThemeVariant, out var r) ? r : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public static class BpConverters
{
    public static readonly IValueConverter EqualsParameter =
        new FuncValueConverter<object?, object?, bool>((v, p) => Equals(v?.ToString(), p?.ToString()));

    public static readonly IValueConverter HexToBrush =
        new FuncValueConverter<string?, IBrush?>(hex => hex is not null && Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : null);

    public static readonly IValueConverter Not = new FuncValueConverter<bool, bool>(b => !b);

    public static readonly IValueConverter RightIfTrue = new FuncValueConverter<bool, TextAlignment>(b => b ? TextAlignment.Right : TextAlignment.Left);

    /// <summary>Shows a row of raw spreadsheet cells as one line (import sample preview).</summary>
    public static readonly IValueConverter JoinCells = new FuncValueConverter<IEnumerable<string>?, string>(cells => cells is null ? "" : string.Join("  |  ", cells));

    public static readonly IValueConverter MinutesLabel =
        new FuncValueConverter<int, string>(m => m switch { 0 => "Never", 1 => "1 minute", 60 => "1 hour", _ => $"{m} minutes" });

    public static readonly IValueConverter StrengthBrush = new FuncValueConverter<int, IBrush?>(s =>
        Avalonia.Application.Current!.TryGetResource(s switch { <= 0 => "Bp.Negative", 1 => "Bp.Warning", _ => "Bp.Positive" },
            Avalonia.Application.Current.ActualThemeVariant, out var r) ? r as IBrush : null);
}
