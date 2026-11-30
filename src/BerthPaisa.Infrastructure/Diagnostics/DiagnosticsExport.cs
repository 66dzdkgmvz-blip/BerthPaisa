// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using BerthPaisa.Infrastructure.IO;
using BerthPaisa.Infrastructure.Persistence;

namespace BerthPaisa.Infrastructure.Diagnostics;

public sealed record DiagnosticsEntry(string Name, string Content);

/// <summary>
/// Builds a diagnostics bundle the user can read in full before saving it. It contains only redacted log lines, app and OS versions,
/// schema version, table row counts and integrity findings. It never contains financial records, names, amounts, keys or file paths
/// under the user profile. Nothing is sent anywhere; the user decides what to do with the saved file.
/// </summary>
public static class DiagnosticsExport
{
    public static IReadOnlyList<DiagnosticsEntry> Build(string appVersion, string dataRoot, int workspaceCount, AppLog log,
        int? schemaVersion = null, IReadOnlyDictionary<string, long>? tableCounts = null, IReadOnlyList<IntegrityFinding>? findings = null,
        IReadOnlyList<string>? recoveryHistory = null, int logDays = 7)
    {
        var entries = new List<DiagnosticsEntry>();
        var sys = new StringBuilder()
            .AppendLine($"App version: {appVersion}")
            .AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})")
            .AppendLine($".NET: {RuntimeInformation.FrameworkDescription}, process {RuntimeInformation.ProcessArchitecture}")
            .AppendLine($"Data folder present: {Directory.Exists(dataRoot)}; workspaces: {workspaceCount}")
            .AppendLine($"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}");
        if (schemaVersion is int v) sys.AppendLine($"Open workspace schema version: {v}");
        entries.Add(new DiagnosticsEntry("system.txt", sys.ToString()));

        if (tableCounts is not null)
            entries.Add(new DiagnosticsEntry("table-counts.txt", string.Join(Environment.NewLine, tableCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}: {k.Value}"))));
        if (findings is not null)
            entries.Add(new DiagnosticsEntry("integrity.txt", findings.Count == 0 ? "No problems found." : string.Join(Environment.NewLine, findings.Select(f => $"{f.Check}: {f.Count} — {f.Description}"))));
        if (recoveryHistory is { Count: > 0 })
            entries.Add(new DiagnosticsEntry("recovery-history.txt", Scrub(string.Join(Environment.NewLine, recoveryHistory))));

        var logDir = Path.Combine(dataRoot, "logs");
        if (Directory.Exists(logDir))
        {
            var cutoff = DateTime.UtcNow.Date.AddDays(-logDays);
            foreach (var f in Directory.EnumerateFiles(logDir, "berthpaisa-*.log").Where(f => File.GetLastWriteTimeUtc(f) >= cutoff).OrderBy(f => f))
            {
                string text;
                try { text = File.ReadAllText(f); }
                catch (IOException) { continue; }
                if (text.Length > 2_000_000) text = text[^2_000_000..];
                entries.Add(new DiagnosticsEntry("logs/" + Path.GetFileName(f), Scrub(text)));
            }
        }
        else if (log.Recent.Count > 0)
        {
            entries.Add(new DiagnosticsEntry("logs/recent.log", Scrub(string.Join(Environment.NewLine, log.Recent))));
        }
        return entries;
    }

    /// <summary>Defence in depth: the logger already redacts, but anything resembling the user's name or profile path is removed again.</summary>
    public static string Scrub(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var user = Environment.UserName;
        if (user.Length >= 3) text = text.Replace(user, "[user]", StringComparison.OrdinalIgnoreCase);
        var machine = Environment.MachineName;
        if (machine.Length >= 3) text = text.Replace(machine, "[computer]", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public static void Save(IReadOnlyList<DiagnosticsEntry> entries, string path)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var e in entries)
            {
                using var w = new StreamWriter(zip.CreateEntry(e.Name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(e.Content);
            }
        AtomicFile.WriteAllBytes(path, ms.ToArray());
    }
}
