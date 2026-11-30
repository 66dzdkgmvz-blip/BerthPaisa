// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Data.Converters;

namespace BerthPaisa.App.Controls;

public static class ShellConverters
{
    public static readonly IValueConverter SidebarPixelWidth = new FuncValueConverter<bool, double>(collapsed => collapsed ? 60 : 232);
}
