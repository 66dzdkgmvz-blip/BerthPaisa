// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia.Data.Converters;

namespace BerthPaisa.App.Controls;

public static class TxConverters
{
    public static readonly IValueConverter MoreThanOne = new FuncValueConverter<int, bool>(n => n > 1);
}
