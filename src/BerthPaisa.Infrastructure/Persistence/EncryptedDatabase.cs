// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Infrastructure.Crypto;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Persistence;

/// <summary>
/// Opens SQLite3 Multiple Ciphers databases (ChaCha20-Poly1305 page encryption, authenticated per page).
/// The key is supplied through sqlite3_key on the native handle, so it never appears in a connection string or SQL text.
/// </summary>
public sealed class EncryptedDatabase : IDisposable
{
    private static readonly Lock InitLock = new();
    private static bool _initialized;

    private readonly SecretKey _dbKey;

    public EncryptedDatabase(string path, SecretKey dbKey)
    {
        EnsureNativeLibrary();
        Path = path;
        _dbKey = SecretKey.FromBytes(dbKey.Span);
    }

    public string Path { get; }

    public static void EnsureNativeLibrary()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            SQLitePCL.Batteries_V2.Init();
            _initialized = true;
        }
    }

    /// <summary>Opens a keyed connection. Throws <see cref="WrongKeyOrCorruptException"/> if the key does not match.</summary>
    public SqliteConnection Open(bool readOnly = false) => OpenKeyed(Path, _dbKey, readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate);

    public static SqliteConnection OpenKeyed(string path, SecretKey dbKey, SqliteOpenMode mode)
    {
        EnsureNativeLibrary();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,           // never keep keyed handles alive after lock
            Cache = SqliteCacheMode.Private,
        }.ToString();
        var conn = new SqliteConnection(cs);
        try
        {
            conn.Open();
            var rc = SQLitePCL.raw.sqlite3_key(conn.Handle, dbKey.Span);
            if (rc != SQLitePCL.raw.SQLITE_OK) throw new WrongKeyOrCorruptException("The database key could not be applied.");
            try
            {
                Exec(conn, "SELECT count(*) FROM sqlite_master;");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 26 /*NOTADB*/ or 11 /*CORRUPT*/)
            {
                throw new WrongKeyOrCorruptException("The workspace database could not be decrypted. The key is wrong or the file is damaged.", ex);
            }
            // A 64 MiB page cache: every page read from disk must be decrypted and authenticated, so the default 2 MB cache made
            // queries that touch rows out of index order re-decrypt the same pages repeatedly (measured 2.7 s → see docs/TESTING.md).
            Exec(conn, "PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON; PRAGMA busy_timeout = 5000; PRAGMA cache_size = -65536;");
            if (mode != SqliteOpenMode.ReadOnly) Exec(conn, "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;");
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    internal static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Full SQLite integrity check (pages decrypt and authenticate as a side effect).</summary>
    public static IReadOnlyList<string> IntegrityCheck(SqliteConnection conn, bool quick)
    {
        var problems = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = quick ? "PRAGMA quick_check;" : "PRAGMA integrity_check;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var s = r.GetString(0);
                if (s != "ok") problems.Add(s);
            }
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_check;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) problems.Add($"foreign key violation in {r.GetString(0)}");
        }
        return problems;
    }

    public void Dispose() => _dbKey.Dispose();
}

public sealed class WrongKeyOrCorruptException(string message, Exception? inner = null) : Exception(message, inner);
