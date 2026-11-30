// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.RegularExpressions;

namespace BerthPaisa.Application.PublicData;

/// <summary>
/// The only thing a public-data provider ever receives: a public series identifier such as "MORTGAGE30US".
/// It is validated to contain only A–Z, 0–9 and underscore, so personal data cannot be smuggled into a request.
/// </summary>
public readonly partial record struct PublicSeriesId
{
    public PublicSeriesId(string code)
    {
        if (!Pattern().IsMatch(code)) throw new ArgumentException("A public series id may contain only A–Z, 0–9 and underscore (1–40 characters).", nameof(code));
        Code = code;
    }

    public string Code { get; }
    public override string ToString() => Code;

    [GeneratedRegex("^[A-Z0-9_]{1,40}$")]
    private static partial Regex Pattern();
}

public sealed record PublicObservation(DateOnly Date, decimal Value);

public sealed record PublicFetchResult(IReadOnlyList<PublicObservation> Observations, string SourceUrl);

/// <summary>Replaceable provider of public economic data. Implementations must not send anything except the series id.</summary>
public interface IPublicDataProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    Task<PublicFetchResult> FetchAsync(PublicSeriesId series, CancellationToken ct);
}

public sealed class PublicDataException(string message, Exception? inner = null) : Exception(message, inner);

public enum SeriesFrequency { Daily, Weekly, Monthly, Quarterly }

public sealed record SeriesDefinition(string Code, string Name, string Unit, SeriesFrequency Frequency, string Description, string AssumptionKey);

/// <summary>Benchmarks offered in v1. All are U.S. national averages published by the Federal Reserve Bank of St. Louis (FRED) or its sources.</summary>
public static class SeriesCatalog
{
    public static readonly IReadOnlyList<SeriesDefinition> All =
    [
        new("MORTGAGE30US", "30-year fixed mortgage, U.S. average", "%", SeriesFrequency.Weekly, "Freddie Mac Primary Mortgage Market Survey average via FRED.", "rate.mortgage30"),
        new("MORTGAGE15US", "15-year fixed mortgage, U.S. average", "%", SeriesFrequency.Weekly, "Freddie Mac Primary Mortgage Market Survey average via FRED.", "rate.mortgage15"),
        new("TERMCBAUTO48NS", "48-month new car loan, commercial banks", "%", SeriesFrequency.Quarterly, "Federal Reserve G.19 finance rate via FRED.", "rate.auto48"),
        new("TERMCBPER24NS", "24-month personal loan, commercial banks", "%", SeriesFrequency.Quarterly, "Federal Reserve G.19 finance rate via FRED.", "rate.personal24"),
        new("TERMCBCCALLNS", "Credit card plans, all accounts", "%", SeriesFrequency.Quarterly, "Federal Reserve G.19 interest rate via FRED.", "rate.creditcard"),
        new("DPRIME", "Bank prime loan rate", "%", SeriesFrequency.Daily, "Federal Reserve H.15 via FRED.", "rate.prime"),
        new("FEDFUNDS", "Effective federal funds rate", "%", SeriesFrequency.Monthly, "Federal Reserve H.15 via FRED.", "rate.fedfunds"),
        new("DGS10", "10-year Treasury yield", "%", SeriesFrequency.Daily, "U.S. Treasury constant maturity via FRED.", "rate.treasury10"),
    ];

    public static SeriesDefinition? Find(string code) => All.FirstOrDefault(s => s.Code == code);

    /// <summary>How old the latest observation can be before it is flagged stale (twice the publication interval, plus slack).</summary>
    public static int StaleAfterDays(SeriesFrequency f) => f switch
    {
        SeriesFrequency.Daily => 7, SeriesFrequency.Weekly => 16, SeriesFrequency.Monthly => 70, _ => 200,
    };
}

public sealed record CachedSeries(string Code, DateOnly? LatestDate, decimal? LatestValue, DateTimeOffset? RetrievedUtc, string? SourceUrl, string? LastError, DateTimeOffset? LastErrorUtc,
    IReadOnlyList<PublicObservation> Recent);

public sealed record UserAssumption(string Key, decimal Value, string? Note, DateTimeOffset UpdatedUtc);

public interface IPublicDataStore
{
    Task<CachedSeries?> SeriesAsync(string code, int recent = 60);
    Task SaveObservationsAsync(string code, IReadOnlyList<PublicObservation> observations, string sourceUrl, DateTimeOffset retrievedUtc);
    Task RecordErrorAsync(string code, string error, DateTimeOffset utc);
    Task<IReadOnlyList<UserAssumption>> AssumptionsAsync();
    Task SetAssumptionAsync(string key, decimal? value, string? note);
}

public sealed record BenchmarkView(SeriesDefinition Definition, CachedSeries? Cached, UserAssumption? Override, bool IsStale, int? AgeDays, string Status)
{
    /// <summary>The value calculators should use: the user's override if set, otherwise the latest published value.</summary>
    public decimal? Effective => Override?.Value ?? Cached?.LatestValue;
    public bool UsingOverride => Override is not null;
}

/// <summary>
/// Refreshes enabled public series and reports their freshness. Refreshes never touch user assumptions:
/// manual overrides are stored separately and always win until the user clears them.
/// </summary>
public sealed class PublicDataService(IPublicDataProvider provider, IPublicDataStore store, Func<DateTimeOffset> now)
{
    public static readonly TimeSpan MinRefreshInterval = TimeSpan.FromHours(12);
    public IPublicDataProvider Provider { get; } = provider;

    public async Task<IReadOnlyList<BenchmarkView>> ViewsAsync(int staleOverrideDays = 0)
    {
        var assumptions = (await store.AssumptionsAsync()).ToDictionary(a => a.Key);
        var list = new List<BenchmarkView>();
        foreach (var d in SeriesCatalog.All)
        {
            var c = await store.SeriesAsync(d.Code);
            int? age = c?.LatestDate is DateOnly ld ? DateOnly.FromDateTime(now().UtcDateTime).DayNumber - ld.DayNumber : null;
            var staleDays = staleOverrideDays > 0 ? Math.Max(staleOverrideDays, SeriesCatalog.StaleAfterDays(d.Frequency)) : SeriesCatalog.StaleAfterDays(d.Frequency);
            var stale = c?.LatestDate is null || age > staleDays;
            var status = c?.LatestDate is null
                ? (c?.LastError is not null ? $"Not available: {c.LastError}" : "Not downloaded yet")
                : stale ? $"Stale: latest published value is {age} days old" : $"Current (published {c.LatestDate:MMM d, yyyy})";
            list.Add(new BenchmarkView(d, c, assumptions.GetValueOrDefault(d.AssumptionKey), stale, age, status));
        }
        return list;
    }

    /// <summary>Refreshes series not fetched within the minimum interval (or all, when forced). Failures are recorded, never thrown.</summary>
    public async Task<(int Updated, int Failed, IReadOnlyList<string> Errors)> RefreshAsync(bool force, CancellationToken ct)
    {
        int updated = 0, failed = 0;
        var errors = new List<string>();
        foreach (var d in SeriesCatalog.All)
        {
            ct.ThrowIfCancellationRequested();
            var cached = await store.SeriesAsync(d.Code, recent: 1);
            if (!force && cached?.RetrievedUtc is DateTimeOffset r && now() - r < MinRefreshInterval) continue;
            try
            {
                var result = await Provider.FetchAsync(new PublicSeriesId(d.Code), ct);
                if (result.Observations.Count == 0) throw new PublicDataException("The provider returned no data.");
                await store.SaveObservationsAsync(d.Code, result.Observations, result.SourceUrl, now());
                updated++;
            }
            catch (Exception ex) when (ex is PublicDataException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failed++;
                var msg = ex is PublicDataException ? ex.Message : ex is TaskCanceledException ? "The request timed out." : "The provider could not be reached.";
                errors.Add($"{d.Name}: {msg}");
                await store.RecordErrorAsync(d.Code, msg, now());
            }
        }
        return (updated, failed, errors);
    }
}
