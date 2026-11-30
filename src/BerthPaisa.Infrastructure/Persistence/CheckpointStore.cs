// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text.Json;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.IO;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Persistence;

public sealed record CheckpointInfo(string Id, DateTimeOffset CreatedUtc, string Reason, int SchemaVersion, long SizeBytes, bool Verified, string DatabasePath);

/// <summary>
/// Local recovery checkpoints: encrypted (same key as the workspace), verified copies of the database.
/// A checkpoint is NOT a substitute for a portable backup — it lives on the same disk and needs the same key.
/// </summary>
public sealed class CheckpointStore(string directory, int retention = 5)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string Directory { get; } = directory;
    public int Retention { get; set; } = Math.Max(1, retention);

    public CheckpointInfo Create(SqliteConnection source, SecretKey dbKey, string reason, int schemaVersion)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var now = DateTimeOffset.UtcNow;
        var id = $"{now:yyyyMMdd'T'HHmmssfff'Z'}_{Sanitize(reason)}";
        var dbPath = Path.Combine(Directory, id + ".db");

        using (var dest = EncryptedDatabase.OpenKeyed(dbPath, dbKey, SqliteOpenMode.ReadWriteCreate))
        {
            source.BackupDatabase(dest);
            EncryptedDatabase.Exec(dest, "PRAGMA journal_mode = DELETE;");
        }

        var verified = Verify(source, dbPath, dbKey);
        var info = new CheckpointInfo(id, now, reason, schemaVersion, new FileInfo(dbPath).Length, verified, dbPath);
        AtomicFile.WriteAllBytes(MetaPath(id), JsonSerializer.SerializeToUtf8Bytes(info, Json));
        if (!verified)
            throw new InvalidOperationException("The recovery checkpoint failed verification; the operation was not started.");
        Prune();
        return info;
    }

    public IReadOnlyList<CheckpointInfo> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<CheckpointInfo>();
        foreach (var meta in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                var info = JsonSerializer.Deserialize<CheckpointInfo>(File.ReadAllBytes(meta), Json);
                if (info is not null && File.Exists(Path.Combine(Directory, info.Id + ".db")))
                    list.Add(info with { DatabasePath = Path.Combine(Directory, info.Id + ".db") });
            }
            catch (JsonException) { /* unreadable metadata is skipped, never deleted automatically */ }
        }
        return list.OrderByDescending(c => c.CreatedUtc).ToList();
    }

    /// <summary>Opens the checkpoint and compares table row counts with the source plus an integrity check.</summary>
    public static bool Verify(SqliteConnection source, string checkpointPath, SecretKey dbKey)
    {
        try
        {
            using var cp = EncryptedDatabase.OpenKeyed(checkpointPath, dbKey, SqliteOpenMode.ReadOnly);
            if (EncryptedDatabase.IntegrityCheck(cp, quick: false).Count > 0) return false;
            var a = TableCounts(source);
            var b = TableCounts(cp);
            return a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var n) && n == kv.Value);
        }
        catch (Exception ex) when (ex is SqliteException or WrongKeyOrCorruptException)
        {
            return false;
        }
    }

    /// <summary>Row count per table (no contents). Used to verify copies and in diagnostics.</summary>
    public static Dictionary<string, long> TableCounts(SqliteConnection conn)
    {
        var tables = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) tables.Add(r.GetString(0));
        }
        var result = new Dictionary<string, long>();
        foreach (var t in tables)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT count(*) FROM \"{t.Replace("\"", "\"\"")}\";";
            result[t] = (long)cmd.ExecuteScalar()!;
        }
        return result;
    }

    private void Prune()
    {
        foreach (var old in List().Skip(Retention))
        {
            TryDelete(old.DatabasePath);
            TryDelete(MetaPath(old.Id));
        }
    }

    private string MetaPath(string id) => Path.Combine(Directory, id + ".json");

    private static void TryDelete(string p)
    {
        try { File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string Sanitize(string reason) =>
        new string(reason.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(40).ToArray()) is { Length: > 0 } s ? s : "checkpoint";

    public static string Timestamp(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
}
