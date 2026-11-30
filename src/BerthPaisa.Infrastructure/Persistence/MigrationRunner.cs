// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BerthPaisa.Infrastructure.Crypto;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Persistence;

public sealed record Migration(int Version, string Name, string Sql)
{
    public string Checksum { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sql.ReplaceLineEndings("\n"))));
}

public sealed record MigrationResult(int FromVersion, int ToVersion, CheckpointInfo? Checkpoint);

public sealed class NewerSchemaException(int found, int supported)
    : Exception($"This workspace uses schema version {found}, but this version of the app supports up to {supported}. Install a newer BerthPaisa to open it.");

public sealed class MigrationFailedException(string message, CheckpointInfo? checkpoint, Exception? inner = null) : Exception(message, inner)
{
    public CheckpointInfo? Checkpoint { get; } = checkpoint;
}

/// <summary>
/// Applies versioned, checksummed SQL migrations embedded in this assembly (Persistence/Migrations/NNNN_name.sql).
/// Safety protocol for an existing workspace:
///   1. validate (quick_check)  2. create encrypted checkpoint  3. verify it
///   4. apply each migration in its own transaction  5. full integrity + FK check
/// If step 5 fails the caller restores the checkpoint; the previous copy is never deleted first.
/// </summary>
public sealed partial class MigrationRunner(IReadOnlyList<Migration> migrations)
{
    public IReadOnlyList<Migration> Migrations { get; } = migrations.OrderBy(m => m.Version).ToList();
    public int LatestVersion => Migrations.Count == 0 ? 0 : Migrations[^1].Version;

    public static MigrationRunner FromEmbeddedResources()
    {
        var asm = typeof(MigrationRunner).Assembly;
        var list = new List<Migration>();
        foreach (var name in asm.GetManifestResourceNames())
        {
            var m = ResourceName().Match(name);
            if (!m.Success) continue;
            using var s = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(s, Encoding.UTF8);
            list.Add(new Migration(int.Parse(m.Groups[1].Value), m.Groups[2].Value, reader.ReadToEnd()));
        }
        if (list.GroupBy(x => x.Version).Any(g => g.Count() > 1)) throw new InvalidOperationException("Duplicate migration versions.");
        return new MigrationRunner(list);
    }

    public static int CurrentVersion(SqliteConnection conn)
    {
        EnsureTable(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT coalesce(max(version), 0) FROM schema_migrations;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public MigrationResult Run(SqliteConnection conn, SecretKey dbKey, CheckpointStore checkpoints)
    {
        EnsureTable(conn);
        var applied = Applied(conn);
        var current = applied.Count == 0 ? 0 : applied.Keys.Max();
        if (current > LatestVersion) throw new NewerSchemaException(current, LatestVersion);

        foreach (var (version, checksum) in applied)
        {
            var known = Migrations.FirstOrDefault(m => m.Version == version);
            if (known is not null && !string.Equals(known.Checksum, checksum, StringComparison.OrdinalIgnoreCase))
                throw new MigrationFailedException($"Schema migration {version} differs from the version that was applied. The workspace was not modified.", null);
        }

        var pending = Migrations.Where(m => m.Version > current).ToList();
        if (pending.Count == 0) return new MigrationResult(current, current, null);

        CheckpointInfo? checkpoint = null;
        if (current > 0)
        {
            var problems = EncryptedDatabase.IntegrityCheck(conn, quick: true);
            if (problems.Count > 0)
                throw new MigrationFailedException("The workspace failed validation before upgrade. It was not modified; use Recovery to restore a checkpoint or backup.", null);
            checkpoint = checkpoints.Create(conn, dbKey, $"pre-migration-v{pending[^1].Version}", current);
        }

        foreach (var m in pending)
        {
            using var tx = conn.BeginTransaction();
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = m.Sql;
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO schema_migrations(version, name, checksum, applied_utc) VALUES ($v, $n, $c, $t);";
                    cmd.Parameters.AddWithValue("$v", m.Version);
                    cmd.Parameters.AddWithValue("$n", m.Name);
                    cmd.Parameters.AddWithValue("$c", m.Checksum);
                    cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                tx.Rollback();
                throw new MigrationFailedException($"Upgrade step {m.Version} ({m.Name}) failed and was rolled back.", checkpoint, ex);
            }
        }

        var post = EncryptedDatabase.IntegrityCheck(conn, quick: false);
        if (post.Count > 0)
            throw new MigrationFailedException("The upgraded workspace failed validation. Restore the pre-upgrade checkpoint.", checkpoint);

        return new MigrationResult(current, LatestVersion, checkpoint);
    }

    private static void EnsureTable(SqliteConnection conn) =>
        EncryptedDatabase.Exec(conn, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version     INTEGER PRIMARY KEY,
                name        TEXT NOT NULL,
                checksum    TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """);

    private static Dictionary<int, string> Applied(SqliteConnection conn)
    {
        var d = new Dictionary<int, string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT version, checksum FROM schema_migrations;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetInt32(0)] = r.GetString(1);
        return d;
    }

    [GeneratedRegex(@"\.Migrations\.(\d{4})_([A-Za-z0-9_]+)\.sql$")]
    private static partial Regex ResourceName();
}
