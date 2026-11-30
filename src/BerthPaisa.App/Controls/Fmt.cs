// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using Avalonia.Data.Converters;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.App.Controls;

/// <summary>Display formatting for financial values. Money is always decimal; nothing here does arithmetic beyond sign checks.</summary>
public static class Fmt
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static string Money(decimal v) => MoneyMath.Format(v);
    public static string MoneySigned(decimal v) => MoneyMath.Format(v, showPlus: true);
    public static string MoneyWhole(decimal v) => MoneyMath.Format(v, whole: true);
    public static string Date(DateOnly d) => d.Year == DateTime.Today.Year ? d.ToString("MMM d", Us) : d.ToString("MMM d, yyyy", Us);
    public static string DateLong(DateOnly d) => d.ToString("dddd, MMMM d, yyyy", Us);
    public static string Percent(decimal ratio, int digits = 1) => MoneyMath.FormatPercent(ratio, digits);
    public static string MonthName(int year, int month) => new DateTime(year, month, 1).ToString("MMM yyyy", Us);

    public static readonly IValueConverter MoneyConverter = new FuncValueConverter<decimal, string>(Money);
    public static readonly IValueConverter MoneySignedConverter = new FuncValueConverter<decimal, string>(MoneySigned);
    public static readonly IValueConverter MoneyWholeConverter = new FuncValueConverter<decimal, string>(MoneyWhole);
    public static readonly IValueConverter MoneyAbsConverter = new FuncValueConverter<decimal, string>(v => Money(Math.Abs(v)));
    public static readonly IValueConverter NullableMoneyConverter = new FuncValueConverter<decimal?, string>(v => v is null ? "—" : Money(v.Value));
    public static readonly IValueConverter IsPositive = new FuncValueConverter<decimal, bool>(v => v > 0);
    public static readonly IValueConverter IsNegative = new FuncValueConverter<decimal, bool>(v => v < 0);
    public static readonly IValueConverter IsNonZero = new FuncValueConverter<decimal, bool>(v => v != 0);
    public static readonly IValueConverter DateConverter = new FuncValueConverter<DateOnly, string>(Date);
    public static readonly IValueConverter NullableDateConverter = new FuncValueConverter<DateOnly?, string>(d => d is null ? "—" : Date(d.Value));
    public static readonly IValueConverter PercentConverter = new FuncValueConverter<decimal, string>(v => Percent(v));
    public static readonly IValueConverter StringNotEmpty = new FuncValueConverter<string?, bool>(s => !string.IsNullOrEmpty(s));
    public static readonly IValueConverter CountNotZero = new FuncValueConverter<int, bool>(n => n != 0);
    public static readonly IValueConverter CountZero = new FuncValueConverter<int, bool>(n => n == 0);

    /// <summary>"EmergencyFund" → "Emergency fund", "DebtPayment" → "Debt payment".</summary>
    public static string Words(object? e)
    {
        var s = e?.ToString() ?? "";
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i])) sb.Append(' ').Append(char.ToLowerInvariant(s[i]));
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public static readonly IValueConverter EnumWords = new FuncValueConverter<object?, string>(Words);
}
