// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Security;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.IO;
using BerthPaisa.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Workspaces;

/// <summary>
/// On-disk workspace layout (one folder per workspace under &lt;DataRoot&gt;/workspaces/&lt;id&gt;):
///   workspace.json   non-secret metadata (display name, demo flag)
///   keys.json        wrapped data-encryption key envelopes
///   workspace.db     SQLite3MC-encrypted database (+ -wal/-shm while open)
///   attachments/     AES-GCM encrypted document blobs
///   checkpoints/     verified encrypted recovery checkpoints
///   quarantine/      databases set aside during recovery (never auto-deleted)
///   recovery.log     non-sensitive recovery history (JSON lines)
/// </summary>
public sealed class WorkspaceStore(string dataRoot, IDeviceKeyProtector deviceProtector, AppLog log)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string DataRoot { get; } = dataRoot;
    public IDeviceKeyProtector DeviceProtector { get; } = deviceProtector;
    private string WorkspacesRoot => Path.Combine(DataRoot, "workspaces");

    public IReadOnlyList<WorkspaceSummary> List()
    {
        if (!Directory.Exists(WorkspacesRoot)) return [];
        var list = new List<WorkspaceSummary>();
        foreach (var dir in Directory.EnumerateDirectories(WorkspacesRoot))
        {
            var meta = Path.Combine(dir, "workspace.json");
            if (!File.Exists(meta) || !File.Exists(Path.Combine(dir, "keys.json"))) continue;
            try
            {
                var m = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllBytes(meta), Json)!;
                var ring = WorkspaceKeyring.Load(Path.Combine(dir, "keys.json"));
                list.Add(new WorkspaceSummary(m.Id, m.Name, m.IsDemo, m.CreatedUtc, ring.HasDeviceEnvelope));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                log.Warn("workspace.list.unreadable", ("errorType", ex.GetType().Name));
            }
        }
        return list.OrderBy(w => w.IsDemo).ThenBy(w => w.CreatedUtc).ToList();
    }

    public WorkspaceCreated Create(string name, string password, bool isDemo = false)
    {
        PasswordPolicy.Validate(password);
        var id = Guid.CreateVersion7();
        var paths = new WorkspacePaths(Path.Combine(WorkspacesRoot, id.ToString("N")));
        Directory.CreateDirectory(paths.Root);
        try
        {
            var (ring, dek, recovery) = WorkspaceKeyring.Create(paths.Keys, id, password);
            using (dek)
            {
                using var dbKey = Subkeys.Derive(dek, id, Subkeys.Database);
                using (var conn = EncryptedDatabase.OpenKeyed(paths.Database, dbKey, SqliteOpenMode.ReadWriteCreate))
                {
                    MigrationRunner.FromEmbeddedResources().Run(conn, dbKey, new CheckpointStore(paths.Checkpoints));
                }
                var meta = new WorkspaceMeta { Id = id, Name = name.Trim(), IsDemo = isDemo, CreatedUtc = DateTimeOffset.UtcNow, FormatVersion = 1 };
                AtomicFile.WriteAllBytes(paths.Meta, JsonSerializer.SerializeToUtf8Bytes(meta, Json));
                log.Info("workspace.created", ("demo", isDemo));
                return new WorkspaceCreated(new WorkspaceSummary(id, meta.Name, isDemo, meta.CreatedUtc, ring.HasDeviceEnvelope), recovery);
            }
        }
        catch
        {
            // A half-created workspace contains no user data yet; remove it so it does not appear in the list.
            try { Directory.Delete(paths.Root, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    public async Task<WorkspaceSession> UnlockAsync(Guid workspaceId, UnlockMethod method, string? secret, CancellationToken ct = default)
    {
        var paths = PathsFor(workspaceId);
        var ring = WorkspaceKeyring.Load(paths.Keys);
        SecretKey dek;
        try
        {
            dek = method switch
            {
                UnlockMethod.Password => ring.UnlockWithPassword(secret ?? ""),
                UnlockMethod.RecoveryKey => ring.UnlockWithRecoveryKey(secret ?? ""),
                UnlockMethod.Device => await ring.UnlockWithDeviceAsync(DeviceProtector, ct),
                _ => throw new ArgumentOutOfRangeException(nameof(method)),
            };
        }
        catch (InvalidCredentialException ex)
        {
            log.Info("workspace.unlock.rejected", ("method", method.ToString()));
            throw new UnlockFailedException(ex.Message, ex);
        }
        catch (DeviceKeyProtectorException ex)
        {
            log.Info("workspace.unlock.device-failed", ("reason", ex.Reason.ToString()));
            throw new UnlockFailedException(ex.Message, ex);
        }

        try
        {
            var session = WorkspaceSession.Open(Summary(workspaceId, ring), paths, ring, dek, log);
            log.Info("workspace.unlocked", ("method", method.ToString()));
            return session;
        }
        catch
        {
            dek.Dispose();
            throw;
        }
    }

    public bool Exists(Guid workspaceId) => File.Exists(new WorkspacePaths(Path.Combine(WorkspacesRoot, workspaceId.ToString("N"))).Keys);

    /// <summary>
    /// Installs a verified restored database and attachment folder as a workspace on this device, with a new password and a new recovery key.
    /// The workspace keeps its id (subkeys are bound to it). Fails if a workspace with that id already exists here.
    /// </summary>
    internal WorkspaceCreated InstallRestored(Guid id, string name, SecretKey dek, string password, string databaseFile, string? attachmentsDir)
    {
        PasswordPolicy.Validate(password);
        var paths = new WorkspacePaths(Path.Combine(WorkspacesRoot, id.ToString("N")));
        if (Directory.Exists(paths.Root)) throw new WorkspaceException("A workspace from this backup already exists on this device. Unlock it and restore from Settings → Backup instead.");
        Directory.CreateDirectory(paths.Root);
        try
        {
            File.Copy(databaseFile, paths.Database);
            if (attachmentsDir is not null && Directory.Exists(attachmentsDir))
            {
                Directory.CreateDirectory(paths.Attachments);
                foreach (var f in Directory.EnumerateFiles(attachmentsDir, "*.bin")) File.Copy(f, Path.Combine(paths.Attachments, Path.GetFileName(f)));
            }
            var (ring, recovery) = WorkspaceKeyring.CreateForExistingKey(paths.Keys, id, dek, password);
            var meta = new WorkspaceMeta { Id = id, Name = name.Trim(), IsDemo = false, CreatedUtc = DateTimeOffset.UtcNow, FormatVersion = 1 };
            AtomicFile.WriteAllBytes(paths.Meta, JsonSerializer.SerializeToUtf8Bytes(meta, Json));
            log.Info("workspace.restored-new");
            return new WorkspaceCreated(new WorkspaceSummary(id, meta.Name, false, meta.CreatedUtc, ring.HasDeviceEnvelope), recovery);
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(paths.Root, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    public WorkspacePaths PathsFor(Guid workspaceId)
    {
        var paths = new WorkspacePaths(Path.Combine(WorkspacesRoot, workspaceId.ToString("N")));
        if (!File.Exists(paths.Keys)) throw new WorkspaceException("The workspace could not be found.");
        return paths;
    }

    /// <summary>Permanently removes a workspace folder. Used for the demo reset and explicit user deletion only.</summary>
    public void Delete(Guid workspaceId)
    {
        var paths = PathsFor(workspaceId);
        Directory.Delete(paths.Root, recursive: true);
        log.Info("workspace.deleted");
    }

    public void Rename(Guid workspaceId, string name)
    {
        var paths = PathsFor(workspaceId);
        var m = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllBytes(paths.Meta), Json)!;
        m.Name = name.Trim();
        AtomicFile.WriteAllBytes(paths.Meta, JsonSerializer.SerializeToUtf8Bytes(m, Json));
    }

    private WorkspaceSummary Summary(Guid id, WorkspaceKeyring ring)
    {
        var m = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllBytes(PathsFor(id).Meta), Json)!;
        return new WorkspaceSummary(id, m.Name, m.IsDemo, m.CreatedUtc, ring.HasDeviceEnvelope);
    }

    internal sealed class WorkspaceMeta
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public bool IsDemo { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public int FormatVersion { get; set; }
    }
}

public sealed record WorkspacePaths(string Root)
{
    public string Meta => Path.Combine(Root, "workspace.json");
    public string Keys => Path.Combine(Root, "keys.json");
    public string Database => Path.Combine(Root, "workspace.db");
    public string Attachments => Path.Combine(Root, "attachments");
    public string Checkpoints => Path.Combine(Root, "checkpoints");
    public string Quarantine => Path.Combine(Root, "quarantine");
    public string RecoveryLog => Path.Combine(Root, "recovery.log");
}

public static class PasswordPolicy
{
    public const int MinimumLength = 12;

    public static void Validate(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumLength)
            throw new WorkspaceException($"Use at least {MinimumLength} characters for the workspace password.");
        if (password.Length > 1024)
            throw new WorkspaceException("The password is too long.");
    }
}
