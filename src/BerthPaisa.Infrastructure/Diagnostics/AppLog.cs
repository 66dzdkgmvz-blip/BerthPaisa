// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BerthPaisa.Infrastructure.Diagnostics;

/// <summary>
/// Local diagnostic log with redaction by construction:
/// callers log an event name plus fields; only field names on the allow-list keep their values,
/// and only numbers, booleans, enum-like tokens and short identifiers are written. Everything else becomes "[redacted]".
/// Exceptions are reduced to type, HResult and the method names in the stack (no messages, which can contain data).
/// Nothing is ever transmitted.
/// </summary>
public sealed class AppLog
{
    private static readonly HashSet<string> AllowedFields = new(StringComparer.Ordinal)
    {
        "method", "reason", "status", "errorType", "hresult", "version", "fromVersion", "toVersion", "count", "rows", "accepted",
        "rejected", "skipped", "durationMs", "demo", "provider", "series", "httpStatus", "phase", "kind", "module", "problems",
        "bytes", "verified", "attempt", "stack", "theme", "setting",
    };

    private readonly string? _directory;
    private readonly ConcurrentQueue<string> _recent = new();
    private readonly Lock _writeLock = new();

    public AppLog(string? directory)
    {
        _directory = directory;
        if (_directory is not null) Directory.CreateDirectory(_directory);
    }

    public static AppLog Null { get; } = new(null);

    public void Info(string evt, params (string Key, object? Value)[] fields) => Write("INFO", evt, fields);
    public void Warn(string evt, params (string Key, object? Value)[] fields) => Write("WARN", evt, fields);
    public void Error(string evt, Exception ex, params (string Key, object? Value)[] fields) =>
        Write("ERROR", evt, [.. fields, ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("stack", StackSummary(ex))]);

    /// <summary>Recent redacted lines kept in memory for the diagnostics preview.</summary>
    public IReadOnlyList<string> Recent => _recent.ToArray();

    public string? CurrentFile => _directory is null ? null : Path.Combine(_directory, $"berthpaisa-{DateTime.UtcNow:yyyyMMdd}.log");

    public static string Redact(string key, object? value)
    {
        if (!AllowedFields.Contains(key)) return "[redacted]";
        return value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            int or long or short or byte or uint or ulong or double or float => Convert.ToString(value, CultureInfo.InvariantCulture)!,
            decimal => "[redacted]",          // money-shaped values are never logged
            Enum e => e.ToString(),
            string s when IsSafeToken(s) => s,
            _ => "[redacted]",
        };
    }

    private static bool IsSafeToken(string s) =>
        s.Length <= 120 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '>' or '|' or ':');

    private void Write(string level, string evt, (string Key, object? Value)[] fields)
    {
        var sb = new StringBuilder();
        sb.Append(DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)).Append(' ').Append(level).Append(' ')
          .Append(IsSafeToken(evt) ? evt : "[event]");
        foreach (var (k, v) in fields) sb.Append(' ').Append(IsSafeToken(k) ? k : "field").Append('=').Append(Redact(k, v));
        var line = sb.ToString();

        _recent.Enqueue(line);
        while (_recent.Count > 500) _recent.TryDequeue(out _);

        if (_directory is null) return;
        lock (_writeLock)
        {
            try { File.AppendAllText(CurrentFile!, line + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { /* logging must never break the app */ }
        }
    }

    private static string StackSummary(Exception ex)
    {
        var frames = new System.Diagnostics.StackTrace(ex, false).GetFrames()
            .Select(f => f.GetMethod())
            .Where(m => m?.DeclaringType is not null)
            .Take(6)
            .Select(m => $"{m!.DeclaringType!.Name}.{m.Name}");
        return string.Join(">", frames);
    }

    public static string ToJsonPreview(IEnumerable<string> lines) => JsonSerializer.Serialize(lines);
}
