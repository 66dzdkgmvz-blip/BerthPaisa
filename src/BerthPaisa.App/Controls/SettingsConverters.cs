// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace BerthPaisa.App.Controls;

public static class SettingsConverters
{
    public static readonly IValueConverter ChildIndent = new FuncValueConverter<bool, Thickness>(child => child ? new Thickness(22, 0, 0, 0) : default);
    public static readonly IValueConverter ParentWeight = new FuncValueConverter<bool, FontWeight>(child => child ? FontWeight.Normal : FontWeight.Medium);
}
