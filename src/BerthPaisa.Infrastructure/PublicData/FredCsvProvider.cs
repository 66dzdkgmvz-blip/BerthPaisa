// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Net;
using BerthPaisa.Application.PublicData;

namespace BerthPaisa.Infrastructure.PublicData;

/// <summary>
/// Reads public series from FRED's CSV download endpoint (no API key, no account).
/// Request contents: GET https://fred.stlouisfed.org/graph/fredgraph.csv?id=&lt;SERIES&gt; with a generic User-Agent.
/// No cookies, no credentials, no referrer, no personal data. Responses are size-limited and strictly parsed.
/// </summary>
public sealed class FredCsvProvider : IPublicDataProvider
{
    public const string BaseUrl = "https://fred.stlouisfed.org/graph/fredgraph.csv";
    public const long MaxResponseBytes = 4 * 1024 * 1024;
    public const int MaxObservations = 600;

    private readonly HttpClient _http;

    public FredCsvProvider(HttpMessageHandler? handler = null)
    {
        handler ??= new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            Credentials = null,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxResponseBytes };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BerthPaisa/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/csv");
    }

    public string ProviderId => "fred";
    public string DisplayName => "FRED (Federal Reserve Bank of St. Louis)";

    public static Uri UrlFor(PublicSeriesId series) => new($"{BaseUrl}?id={series.Code}");

    public async Task<PublicFetchResult> FetchAsync(PublicSeriesId series, CancellationToken ct)
    {
        var url = UrlFor(series);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw new PublicDataException($"The provider responded with HTTP {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new PublicDataException("The response was larger than expected and was ignored.");
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Length > MaxResponseBytes) throw new PublicDataException("The response was larger than expected and was ignored.");
        return new PublicFetchResult(Parse(text), url.ToString());
    }

    /// <summary>Parses "observation_date,SERIES" CSV. Missing values ('.') are skipped; anything else malformed rejects the whole response.</summary>
    public static IReadOnlyList<PublicObservation> Parse(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) throw new PublicDataException("The response contained no observations.");
        var header = lines[0].Split(',');
        if (header.Length != 2 || !header[0].Contains("date", StringComparison.OrdinalIgnoreCase))
            throw new PublicDataException("The response was not in the expected format.");
        var result = new List<PublicObservation>();
        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length != 2) throw new PublicDataException("The response contained a malformed row.");
            if (!DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new PublicDataException("The response contained an invalid date.");
            if (parts[1] == "." || parts[1].Length == 0) continue;
            if (!decimal.TryParse(parts[1], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) || value is < -100 or > 1000)
                throw new PublicDataException("The response contained an invalid value.");
            result.Add(new PublicObservation(date, value));
        }
        if (result.Count == 0) throw new PublicDataException("The response contained no values.");
        return result.OrderBy(o => o.Date).TakeLast(MaxObservations).ToList();
    }
}
