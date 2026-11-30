// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Net;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.PublicData;

namespace BerthPaisa.Infrastructure.PublicData;

/// <summary>
/// Optional delayed end-of-day quotes from Stooq's public CSV endpoint (no account, no key).
/// Request: GET https://stooq.com/q/l/?s=&lt;ticker&gt;.us&amp;f=sd2c&amp;h&amp;e=csv — only the ticker is sent.
/// Quotes may be delayed or unavailable; the app labels their date and source and never invents a price.
/// </summary>
public sealed class StooqPriceProvider : IMarketPriceProvider
{
    private readonly HttpClient _http;

    public StooqPriceProvider(HttpMessageHandler? handler = null)
    {
        handler ??= new SocketsHttpHandler { UseCookies = false, Credentials = null, AllowAutoRedirect = true, MaxAutomaticRedirections = 3 };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BerthPaisa/1.0");
    }

    public string ProviderId => "stooq";
    public string DisplayName => "Stooq (delayed end-of-day quotes)";

    public static Uri UrlFor(TickerSymbol t)
    {
        var symbol = t.Value.Contains('.') ? t.Value.ToLowerInvariant() : t.Value.ToLowerInvariant() + ".us";
        return new Uri($"https://stooq.com/q/l/?s={Uri.EscapeDataString(symbol)}&f=sd2c&h&e=csv");
    }

    public async Task<(DateOnly Date, decimal Close, string SourceUrl)> LatestCloseAsync(TickerSymbol ticker, CancellationToken ct)
    {
        var url = UrlFor(ticker);
        using var response = await _http.GetAsync(url, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw new PublicDataException($"The quote service responded with HTTP {(int)response.StatusCode}.");
        var text = await response.Content.ReadAsStringAsync(ct);
        var (date, close) = Parse(text);
        return (date, close, url.ToString());
    }

    /// <summary>Parses "Symbol,Date,Close" + one data row. "N/D" means no data.</summary>
    public static (DateOnly Date, decimal Close) Parse(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || !lines[0].StartsWith("Symbol", StringComparison.OrdinalIgnoreCase)) throw new PublicDataException("The quote response was not in the expected format.");
        var parts = lines[1].Split(',');
        if (parts.Length < 3 || parts[1] == "N/D" || parts[2] == "N/D") throw new PublicDataException("No quote is available for this symbol.");
        if (!DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) throw new PublicDataException("The quote had an invalid date.");
        if (!decimal.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var c) || c <= 0 || c > 10_000_000) throw new PublicDataException("The quote had an invalid price.");
        return (d, c);
    }
}
