// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Workspaces;

/// <summary>
/// Guided recovery that works even when the workspace database cannot be opened normally.
/// Restoring never deletes the current database: it is moved to quarantine/&lt;timestamp&gt;/ first,
/// and moved back automatically if the restored copy does not verify.
/// </summary>
public sealed class WorkspaceRecovery(WorkspaceStore store, AppLog log)
{
    /// <summary>Unwraps the key without opening the database (password or recovery key only).</summary>
    public SecretKey UnwrapKey(Guid workspaceId, UnlockMethod method, string secret)
    {
        var ring = WorkspaceKeyring.Load(store.PathsFor(workspaceId).Keys);
        try
        {
            return method switch
            {
                UnlockMethod.Password => ring.UnlockWithPassword(secret),
                UnlockMethod.RecoveryKey => ring.UnlockWithRecoveryKey(secret),
                _ => throw new UnlockFailedException("Use the password or recovery key for recovery."),
            };
        }
        catch (InvalidCredentialException ex)
        {
            throw new UnlockFailedException(ex.Message, ex);
        }
    }

    public IReadOnlyList<RecoveryCheckpoint> ListCheckpoints(Guid workspaceId) =>
        new CheckpointStore(store.PathsFor(workspaceId).Checkpoints).List()
            .Select(c => new RecoveryCheckpoint(c.Id, c.CreatedUtc, c.Reason, c.SchemaVersion, c.SizeBytes, c.Verified)).ToList();

    public IReadOnlyList<string> History(Guid workspaceId)
    {
        var p = store.PathsFor(workspaceId).RecoveryLog;
        return File.Exists(p) ? File.ReadAllLines(p).Reverse().Take(200).ToList() : [];
    }

    /// <summary>
    /// Replaces the workspace database with a checkpoint. Any open session for this workspace must be disposed first.
    /// </summary>
    public void RestoreCheckpoint(Guid workspaceId, SecretKey dataKey, string checkpointId)
    {
        var paths = store.PathsFor(workspaceId);
        var cp = new CheckpointStore(paths.Checkpoints).List().FirstOrDefault(c => c.Id == checkpointId)
                 ?? throw new WorkspaceException("That checkpoint no longer exists.");
        using var dbKey = Subkeys.Derive(dataKey, workspaceId, Subkeys.Database);

        // 1. The checkpoint must open and pass a full integrity check before anything is touched.
        using (var check = EncryptedDatabase.OpenKeyed(cp.DatabasePath, dbKey, SqliteOpenMode.ReadOnly))
        {
            if (EncryptedDatabase.IntegrityCheck(check, quick: false).Count > 0)
                throw new WorkspaceException("The checkpoint failed its integrity check and was not restored.");
        }

        ReplaceDatabase(paths, cp.DatabasePath, dbKey, $"restore-checkpoint {cp.Id}");
    }

    /// <summary>Shared by checkpoint restore and backup restore: quarantine current → install candidate → verify → roll back on failure.</summary>
    internal void ReplaceDatabase(WorkspacePaths paths, string candidateDb, SecretKey dbKey, string reason)
    {
        SqliteConnection.ClearAllPools();
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        var quarantine = Path.Combine(paths.Quarantine, stamp);
        Directory.CreateDirectory(quarantine);

        var staged = paths.Database + ".restoring";
        File.Copy(candidateDb, staged, overwrite: true);

        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var f = paths.Database + suffix;
                if (!File.Exists(f)) continue;
                var dest = Path.Combine(quarantine, Path.GetFileName(f));
                File.Move(f, dest);
                moved.Add((f, dest));
            }
            File.Move(staged, paths.Database);

            using (var verify = EncryptedDatabase.OpenKeyed(paths.Database, dbKey, SqliteOpenMode.ReadWrite))
            {
                if (EncryptedDatabase.IntegrityCheck(verify, quick: false).Count > 0)
                    throw new WorkspaceException("The restored database did not verify.");
            }
            SqliteConnection.ClearAllPools();
            Append(paths, "restored", $"{reason}; previous database kept in quarantine/{stamp}");
            log.Info("recovery.restored", ("kind", reason.Split(' ')[0]));
        }
        catch (Exception ex)
        {
            // Roll back: put the original files back exactly as they were.
            SqliteConnection.ClearAllPools();
            if (File.Exists(paths.Database) && moved.Count > 0) File.Delete(paths.Database);
            foreach (var (from, to) in moved) File.Move(to, from, overwrite: true);
            if (File.Exists(staged)) File.Delete(staged);
            Append(paths, "restore-failed", reason);
            log.Error("recovery.restore.failed", ex);
            throw ex as WorkspaceException ?? new WorkspaceException("Restore failed; the existing workspace was left unchanged.", ex);
        }
    }

    private static void Append(WorkspacePaths paths, string evt, string detail)
    {
        try { File.AppendAllText(paths.RecoveryLog, JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, evt, detail }) + Environment.NewLine); }
        catch (IOException) { }
    }
}
