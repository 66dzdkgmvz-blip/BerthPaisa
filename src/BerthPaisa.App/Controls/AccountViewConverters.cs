// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Data.Converters;

namespace BerthPaisa.App.Controls;

public static class AccountViewConverters
{
    public static readonly IValueConverter ArchivedOpacity = new FuncValueConverter<bool, double>(archived => archived ? 0.55 : 1.0);
}
