// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;

namespace BerthPaisa.Domain.Money;

/// <summary>ISO-4217 currency with its minor-unit digits. USD is the v1 reporting currency.</summary>
public sealed record CurrencyInfo(string Code, int Digits, string Symbol)
{
    public static readonly CurrencyInfo Usd = new("USD", 2, "$");

    private static readonly Dictionary<string, CurrencyInfo> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = Usd,
        ["EUR"] = new("EUR", 2, "€"),
        ["GBP"] = new("GBP", 2, "£"),
        ["CAD"] = new("CAD", 2, "CA$"),
        ["INR"] = new("INR", 2, "₹"),
        ["JPY"] = new("JPY", 0, "¥"),
        ["AUD"] = new("AUD", 2, "A$"),
        ["MXN"] = new("MXN", 2, "MX$"),
        ["CHF"] = new("CHF", 2, "CHF "),
    };

    public static CurrencyInfo Get(string code) =>
        Known.TryGetValue(code, out var c) ? c : throw new ArgumentException($"Unsupported currency '{code}'.", nameof(code));

    public static bool IsSupported(string code) => Known.ContainsKey(code);
    public static IReadOnlyCollection<CurrencyInfo> All => Known.Values;
}

/// <summary>
/// Monetary arithmetic policy (see docs/FINANCIAL_CALCULATIONS.md):
///  • All money is System.Decimal (base-10, 28–29 significant digits). Binary floating point is never used for money.
///  • Persisted money is INTEGER minor units (cents) plus a currency code.
///  • Presentation and persistence round half away from zero to the currency's minor digits.
///  • Intermediate calculations (interest, projections) keep full decimal precision and round only at
///    documented points (e.g. each amortization period's interest and principal).
/// </summary>
public static class MoneyMath
{
    private static readonly decimal[] Pow10 = [1m, 10m, 100m, 1000m, 10000m];

    public static decimal Round(decimal value, int digits = 2) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    public static long ToMinor(decimal amount, int digits = 2) => checked((long)Round(amount * Pow10[digits], 0));

    public static decimal FromMinor(long minor, int digits = 2) => minor / Pow10[digits];

    /// <summary>Splits an amount into n parts that sum exactly to the original (remainder cents go to the first parts).</summary>
    public static decimal[] Allocate(decimal amount, int parts, int digits = 2)
    {
        if (parts <= 0) throw new ArgumentOutOfRangeException(nameof(parts));
        var minor = ToMinor(amount, digits);
        var baseShare = minor / parts;
        var remainder = minor % parts;
        var result = new decimal[parts];
        for (var i = 0; i < parts; i++)
            result[i] = FromMinor(baseShare + (i < Math.Abs(remainder) ? Math.Sign(remainder) : 0), digits);
        return result;
    }

    /// <summary>Allocates an amount proportionally to weights; result sums exactly to the amount.</summary>
    public static decimal[] AllocateByWeights(decimal amount, IReadOnlyList<decimal> weights, int digits = 2)
    {
        var total = weights.Sum();
        if (weights.Count == 0) return [];
        if (total == 0) return Allocate(amount, weights.Count, digits);
        var minor = ToMinor(amount, digits);
        var shares = weights.Select(w => (long)Math.Floor(minor * w / total)).ToArray();
        var left = minor - shares.Sum();
        // Distribute leftover cents by largest fractional remainder (deterministic tie-break by index).
        var order = weights.Select((w, i) => (Frac: minor * w / total - Math.Floor(minor * w / total), i))
            .OrderByDescending(x => x.Frac).ThenBy(x => x.i).Select(x => x.i).ToList();
        for (var k = 0; k < left; k++) shares[order[k % order.Count]]++;
        return shares.Select(s => FromMinor(s, digits)).ToArray();
    }

    public static string Format(decimal amount, string currency = "USD", bool showPlus = false, bool whole = false)
    {
        var c = CurrencyInfo.IsSupported(currency) ? CurrencyInfo.Get(currency) : CurrencyInfo.Usd;
        var digits = whole ? 0 : c.Digits;
        var abs = Round(Math.Abs(amount), digits).ToString("N" + digits, CultureInfo.GetCultureInfo("en-US"));
        var sign = amount < 0 ? "−" : showPlus && amount > 0 ? "+" : "";
        return $"{sign}{c.Symbol}{abs}";
    }

    public static string FormatPercent(decimal ratio, int digits = 1) =>
        (ratio * 100m).ToString("N" + digits, CultureInfo.GetCultureInfo("en-US")) + "%";

    /// <summary>Parses user-typed money ("$1,234.50", "(12.00)", "-12", "1 234,50" is not accepted). Returns null if invalid.</summary>
    public static decimal? ParseUserAmount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().Replace("$", "").Replace(",", "").Replace(" ", "").Replace("−", "-");
        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { negative = true; s = s[1..^1]; }
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        if (Math.Abs(v) > 1_000_000_000_000m) return null;
        return negative ? -v : v;
    }
}

/// <summary>A conversion applied to a foreign-currency amount; the original is always preserved alongside.</summary>
public sealed record FxConversion(decimal OriginalAmount, string OriginalCurrency, decimal Rate, DateOnly RateDate, string ReportingCurrency)
{
    public decimal ReportingAmount => MoneyMath.Round(OriginalAmount * Rate, CurrencyInfo.Get(ReportingCurrency).Digits);
}
