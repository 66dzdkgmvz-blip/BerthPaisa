// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Infrastructure.Persistence;

/// <summary>Conversions between domain values and their storage representation.</summary>
internal static class Db
{
    static Db() => Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;

    public static void Init() { }

    public static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateOnly? DN(string? s) => s is null ? null : D(s);
    public static string? DN(DateOnly? d) => d is null ? null : D(d.Value);

    public static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    public static long M(decimal amount) => MoneyMath.ToMinor(amount);
    public static decimal M(long minor) => MoneyMath.FromMinor(minor);
    public static long? MN(decimal? amount) => amount is null ? null : M(amount.Value);
    public static decimal? MN(long? minor) => minor is null ? null : M(minor.Value);

    public static string Dec(decimal v) => v.ToString(CultureInfo.InvariantCulture);
    public static string? DecN(decimal? v) => v?.ToString(CultureInfo.InvariantCulture);
    public static decimal Dec(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    public static decimal? DecN(string? s) => s is null ? null : Dec(s);

    public static string G(Guid g) => g.ToString();
    public static string? GN(Guid? g) => g?.ToString();
    public static Guid G(string s) => Guid.Parse(s);
    public static Guid? GN(string? s) => s is null ? null : Guid.Parse(s);

    public static string E<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
    public static T E<T>(string s) where T : struct, Enum => Enum.Parse<T>(s, ignoreCase: true);

    public static List<string> Ids(IEnumerable<Guid> ids) => ids.Select(G).ToList();

    /// <summary>Builds a safe FTS5 prefix query from user text: alphanumeric tokens only, each quoted.</summary>
    public static string? FtsQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var tokens = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in text + " ")
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); }
        }
        return tokens.Count == 0 ? null : string.Join(' ', tokens.Take(8).Select(t => $"\"{t}\"*"));
    }
}
