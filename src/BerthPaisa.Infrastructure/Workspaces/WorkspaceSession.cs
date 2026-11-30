// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Workspaces;

/// <summary>
/// An unlocked workspace. Owns the key material and the single primary connection.
/// All database work is serialised through <see cref="RunAsync{T}"/> on a background thread so the UI stays responsive.
/// Disposing the session is "lock": the connection closes and every key buffer is zeroed.
/// </summary>
public sealed class WorkspaceSession : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SecretKey _dataKey;
    private readonly SecretKey _dbKey;
    private readonly WorkspaceKeyring _keyring;
    private readonly AppLog _log;
    private SqliteConnection? _connection;

    private WorkspaceSession(WorkspaceSummary summary, WorkspacePaths paths, WorkspaceKeyring keyring, SecretKey dataKey, AppLog log)
    {
        Summary = summary;
        Paths = paths;
        _keyring = keyring;
        _dataKey = dataKey;
        _log = log;
        _dbKey = Subkeys.Derive(dataKey, summary.Id, Subkeys.Database);
        AttachmentKey = Subkeys.Derive(dataKey, summary.Id, Subkeys.Attachments);
        Checkpoints = new CheckpointStore(paths.Checkpoints);
    }

    public WorkspaceSummary Summary { get; private set; }
    public WorkspacePaths Paths { get; }
    public CheckpointStore Checkpoints { get; }
    public MigrationResult? LastMigration { get; private set; }
    public IntegrityReport? StartupIntegrity { get; private set; }
    internal SecretKey AttachmentKey { get; }
    internal SecretKey DataKey => _dataKey;
    internal SecretKey DatabaseKey => _dbKey;
    public bool IsDisposed { get; private set; }

    public event EventHandler? DataChanged;

    internal static WorkspaceSession Open(WorkspaceSummary summary, WorkspacePaths paths, WorkspaceKeyring keyring, SecretKey dataKey, AppLog log)
    {
        var s = new WorkspaceSession(summary, paths, keyring, dataKey, log);
        try
        {
            s._connection = EncryptedDatabase.OpenKeyed(paths.Database, s._dbKey, SqliteOpenMode.ReadWrite);
            var problems = EncryptedDatabase.IntegrityCheck(s._connection, quick: true);
            s.StartupIntegrity = new IntegrityReport(problems.Count == 0, problems, MigrationRunner.CurrentVersion(s._connection));
            if (problems.Count > 0)
            {
                log.Warn("workspace.integrity.failed", ("problems", problems.Count));
                s.AppendRecoveryHistory("integrity-check-failed", $"{problems.Count} problem(s) at startup");
                return s; // caller shows recovery guidance; no migrations are attempted on a damaged database
            }
            var runner = MigrationRunner.FromEmbeddedResources();
            s.LastMigration = runner.Run(s._connection, s._dbKey, s.Checkpoints);
            if (s.LastMigration.Checkpoint is not null)
            {
                s.AppendRecoveryHistory("migration", $"v{s.LastMigration.FromVersion} → v{s.LastMigration.ToVersion}; checkpoint {s.LastMigration.Checkpoint.Id}");
                log.Info("workspace.migrated", ("fromVersion", s.LastMigration.FromVersion), ("toVersion", s.LastMigration.ToVersion));
            }
            return s;
        }
        catch (Exception ex)
        {
            if (ex is MigrationFailedException) s.AppendRecoveryHistory("migration-failed", ex.Message);
            log.Error("workspace.open.failed", ex);
            s.Dispose();
            throw;
        }
    }

    /// <summary>Runs database work on a background thread, serialised with all other work on this workspace.</summary>
    public async Task<T> RunAsync<T>(Func<SqliteConnection, T> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed || _connection is null, this);
            var conn = _connection;
            return await Task.Run(() => work(conn), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task RunAsync(Action<SqliteConnection> work, CancellationToken ct = default) =>
        RunAsync(c => { work(c); return true; }, ct);

    /// <summary>Runs work inside a single transaction; any exception rolls everything back.</summary>
    public Task<T> TransactAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct = default) =>
        RunAsync(conn =>
        {
            using var tx = conn.BeginTransaction();
            var result = work(conn, tx);
            tx.Commit();
            return result;
        }, ct);

    public void NotifyChanged() => DataChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Opens an additional keyed read-only connection for long-running background work.</summary>
    public SqliteConnection OpenReadOnlyConnection() => EncryptedDatabase.OpenKeyed(Paths.Database, _dbKey, SqliteOpenMode.ReadOnly);

    public Task<CheckpointInfo> CreateCheckpointAsync(string reason) =>
        RunAsync(conn => Checkpoints.Create(conn, _dbKey, reason, MigrationRunner.CurrentVersion(conn)));

    /// <summary>Writes a consistent encrypted copy of the database (same key) and returns its table counts and schema version.</summary>
    internal Task<(Dictionary<string, long> Counts, int SchemaVersion)> SnapshotToAsync(string path) =>
        RunAsync(conn =>
        {
            using (var dest = EncryptedDatabase.OpenKeyed(path, _dbKey, SqliteOpenMode.ReadWriteCreate))
            {
                conn.BackupDatabase(dest);
                EncryptedDatabase.Exec(dest, "PRAGMA journal_mode = DELETE;");
            }
            SqliteConnection.ClearAllPools();
            return (CheckpointStore.TableCounts(conn), MigrationRunner.CurrentVersion(conn));
        });

    public Task<IntegrityReport> CheckIntegrityAsync(bool quick = false) =>
        RunAsync(conn =>
        {
            var p = EncryptedDatabase.IntegrityCheck(conn, quick);
            return new IntegrityReport(p.Count == 0, p, MigrationRunner.CurrentVersion(conn));
        });

    // ---- key management (requires the unlocked session) ----

    public void ChangePassword(string newPassword)
    {
        PasswordPolicy.Validate(newPassword);
        _keyring.ChangePassword(_dataKey, newPassword);
        _log.Info("security.password-changed");
    }

    public string RegenerateRecoveryKey()
    {
        var k = _keyring.RegenerateRecoveryKey(_dataKey);
        _log.Info("security.recovery-key-regenerated");
        return k;
    }

    public async Task EnableDeviceUnlockAsync(IDeviceKeyProtector protector, CancellationToken ct = default)
    {
        await _keyring.EnableDeviceUnlockAsync(_dataKey, protector, ct);
        Summary = Summary with { DeviceUnlockEnabled = true };
        _log.Info("security.device-unlock-enabled", ("method", protector.MethodId));
    }

    public async Task DisableDeviceUnlockAsync(IDeviceKeyProtector protector, CancellationToken ct = default)
    {
        await _keyring.DisableDeviceUnlockAsync(protector, ct);
        Summary = Summary with { DeviceUnlockEnabled = false };
        _log.Info("security.device-unlock-disabled");
    }

    internal void AppendRecoveryHistory(string evt, string detail)
    {
        try
        {
            var line = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, evt, detail });
            File.AppendAllText(Paths.RecoveryLog, line + Environment.NewLine);
        }
        catch (IOException) { }
    }

    /// <summary>Closes the database for exclusive file operations (restore). The session is unusable afterwards.</summary>
    internal void CloseConnection()
    {
        _gate.Wait();
        try
        {
            _connection?.Dispose();
            _connection = null;
            SqliteConnection.ClearAllPools();
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _gate.Wait();
        try
        {
            _connection?.Dispose();
            _connection = null;
        }
        finally
        {
            _gate.Release();
        }
        _dbKey.Dispose();
        AttachmentKey.Dispose();
        _dataKey.Dispose();
    }
}
