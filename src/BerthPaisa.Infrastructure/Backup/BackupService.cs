// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Persistence;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BerthPaisa.Infrastructure.Backup;

public sealed record BackupResult(string Path, long SizeBytes, int SchemaVersion, long TransactionCount, int AttachmentCount, bool Verified);

/// <summary>What a backup contains, shown to the user before anything is restored.</summary>
public sealed record BackupInfo(Guid WorkspaceId, string WorkspaceName, DateTimeOffset CreatedUtc, string AppVersion, int SchemaVersion,
    long TransactionCount, long AccountCount, int AttachmentCount, bool ExistsOnThisDevice);

/// <summary>
/// Portable encrypted backups (.bpbackup), independent of this device and of the workspace password.
///
/// File: "BPBACKUP" || u16 version || u32 header length || header JSON || AES-256-GCM chunk stream (see <see cref="AeadChunkWriter"/>).
/// The header holds only the format, the Argon2id parameters and salt and the chunk size: no names, no counts.
/// Keys: master = Argon2id(backup password, salt); stream key and DEK-wrap key are HKDF-SHA256 subkeys of the master.
/// Payload (a zip, inside the encryption): manifest.json (workspace id and name, schema version, table counts, SHA-256 of every file,
/// and the workspace data key sealed with the DEK-wrap key), workspace.db (the SQLite3MC-encrypted snapshot, unchanged) and
/// attachments/*.bin (already encrypted). The decrypted payload therefore never holds plaintext records or a raw key.
/// Every backup is re-opened and verified after writing; every restore is verified before anything is replaced.
/// </summary>
public sealed class BackupService(WorkspaceStore store, WorkspaceRecovery recovery, AppLog log)
{
    public const string Extension = ".bpbackup";
    public const int FormatVersion = 1;
    private const int ChunkSize = 1024 * 1024;
    private static readonly byte[] Magic = "BPBACKUP"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };

    private sealed class Header
    {
        public string Format { get; set; } = "berthpaisa.backup";
        public int Version { get; set; } = FormatVersion;
        public string Kdf { get; set; } = KdfParameters.Argon2id;
        public int MemoryKiB { get; set; }
        public int Iterations { get; set; }
        public int Parallelism { get; set; }
        public string Salt { get; set; } = "";
        public int ChunkSize { get; set; }
    }

    internal sealed class Manifest
    {
        public int FormatVersion { get; set; }
        public Guid WorkspaceId { get; set; }
        public string WorkspaceName { get; set; } = "";
        public DateTimeOffset CreatedUtc { get; set; }
        public string AppVersion { get; set; } = "";
        public int SchemaVersion { get; set; }
        public Dictionary<string, long> TableCounts { get; set; } = [];
        public Dictionary<string, string> Files { get; set; } = [];
        public string SealedDataKey { get; set; } = "";
    }

    private static (SecretKey Stream, SecretKey Wrap) DeriveKeys(string password, KdfParameters kdf)
    {
        using var master = PasswordKdf.Derive(password, kdf);
        return (Hkdf(master, "berthpaisa/backup/v1/stream"), Hkdf(master, "berthpaisa/backup/v1/data-key"));
    }

    private static SecretKey Hkdf(SecretKey master, string info)
    {
        Span<byte> raw = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, master.Span, raw, [], Encoding.UTF8.GetBytes(info));
        try { return SecretKey.FromBytes(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    private static byte[] DekAad(Guid workspaceId) => Encoding.UTF8.GetBytes($"berthpaisa/backup/v1/dek/{workspaceId:D}");

    public static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < PasswordPolicy.MinimumLength)
            throw new WorkspaceException($"Use at least {PasswordPolicy.MinimumLength} characters for the backup password.");
        if (password.Length > 1024) throw new WorkspaceException("The backup password is too long.");
    }

    private string StagingDir()
    {
        var d = Path.Combine(store.DataRoot, "staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void DeleteDir(string d)
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(d)) Directory.Delete(d, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ============================== Create ==============================

    public async Task<BackupResult> CreateAsync(WorkspaceSession session, string destination, string password, string appVersion, KdfParameters? kdf = null)
    {
        ValidatePassword(password);
        if (session.Summary.IsDemo) throw new WorkspaceException("The demo workspace can't be backed up.");
        kdf ??= KdfParameters.NewArgon2id();
        var staging = StagingDir();
        var temp = destination + ".partial";
        try
        {
            var snapshot = Path.Combine(staging, "workspace.db");
            var (counts, schema) = await session.SnapshotToAsync(snapshot);
            var attachmentIds = new List<string>();
            using (var c = EncryptedDatabase.OpenKeyed(snapshot, session.DatabaseKey, SqliteOpenMode.ReadOnly))
                attachmentIds = c.Query<string>("SELECT id FROM attachments").ToList();

            var files = new Dictionary<string, string> { ["workspace.db"] = Sha256File(snapshot) };
            var blobs = new List<(string Entry, string Path)>();
            foreach (var id in attachmentIds)
            {
                var src = Path.Combine(session.Paths.Attachments, Guid.Parse(id).ToString("N") + ".bin");
                if (!File.Exists(src)) continue;   // a missing blob is reported by integrity checks; it can't be backed up
                var copy = Path.Combine(staging, Path.GetFileName(src));
                File.Copy(src, copy);
                var entry = "attachments/" + Path.GetFileName(src);
                files[entry] = Sha256File(copy);
                blobs.Add((entry, copy));
            }

            var (streamKey, wrapKey) = await Task.Run(() => DeriveKeys(password, kdf));
            using (streamKey)
            using (wrapKey)
            {
                var manifest = new Manifest
                {
                    FormatVersion = FormatVersion, WorkspaceId = session.Summary.Id, WorkspaceName = session.Summary.Name, CreatedUtc = DateTimeOffset.UtcNow,
                    AppVersion = appVersion, SchemaVersion = schema, TableCounts = counts, Files = files,
                    SealedDataKey = Convert.ToBase64String(Aead.Seal(wrapKey.Span, session.DataKey.Span, DekAad(session.Summary.Id))),
                };
                var header = new Header { MemoryKiB = kdf.MemoryKiB, Iterations = kdf.Iterations, Parallelism = kdf.Parallelism, Salt = Convert.ToBase64String(kdf.Salt), ChunkSize = ChunkSize };
                var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, Json);
                await Task.Run(() =>
                {
                    using var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                    fs.Write(Magic);
                    fs.Write(BitConverter.GetBytes((ushort)FormatVersion));
                    fs.Write(BitConverter.GetBytes(headerBytes.Length));
                    fs.Write(headerBytes);
                    using (var enc = new AeadChunkWriter(fs, streamKey.Span, SHA256.HashData(headerBytes), ChunkSize))
                    using (var zip = new ZipArchive(enc, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        using (var m = zip.CreateEntry("manifest.json", CompressionLevel.Optimal).Open()) JsonSerializer.Serialize(m, manifest, Json);
                        zip.CreateEntryFromFile(snapshot, "workspace.db", CompressionLevel.NoCompression);
                        foreach (var (entry, path) in blobs) zip.CreateEntryFromFile(path, entry, CompressionLevel.NoCompression);
                    }
                    fs.Flush(flushToDisk: true);
                });
            }

            // Verify by reading everything back with the password before the file takes the destination name.
            using (var staged = await OpenAsync(temp, password))
            {
                if (staged.Manifest.TableCounts.GetValueOrDefault("transactions") != counts.GetValueOrDefault("transactions"))
                    throw new BackupIntegrityException("The new backup did not verify.");
            }
            File.Move(temp, destination, overwrite: true);
            log.Info("backup.created", ("count", counts.GetValueOrDefault("transactions")), ("attachments", blobs.Count));
            return new BackupResult(destination, new FileInfo(destination).Length, schema, counts.GetValueOrDefault("transactions"), blobs.Count, Verified: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
        finally { DeleteDir(staging); }
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    // ============================== Open / inspect ==============================

    /// <summary>A decrypted, fully verified backup in a staging folder. Dispose to delete the staging folder and zero the key.</summary>
    public sealed class StagedBackup : IDisposable
    {
        internal StagedBackup(string dir, Manifest manifest, SecretKey dek, BackupInfo info)
        {
            Directory = dir;
            Manifest = manifest;
            DataKey = dek;
            Info = info;
        }

        internal string Directory { get; }
        internal Manifest Manifest { get; }
        internal SecretKey DataKey { get; }
        public BackupInfo Info { get; }
        internal string DatabasePath => Path.Combine(Directory, "workspace.db");
        internal string AttachmentsPath => Path.Combine(Directory, "attachments");

        public void Dispose()
        {
            DataKey.Dispose();
            DeleteDir(Directory);
        }
    }

    /// <summary>
    /// Decrypts and verifies a backup: authenticated chunks, file hashes, manifest, data key, database integrity and table counts.
    /// Throws <see cref="BackupIntegrityException"/> (wrong password or damaged file) or <see cref="WorkspaceException"/>.
    /// </summary>
    public async Task<StagedBackup> OpenAsync(string path, string password)
    {
        var staging = StagingDir();
        try
        {
            var plainZip = Path.Combine(staging, "payload.zip");
            var header = ReadHeader(path, out var headerBytes, out var payloadOffset);
            var kdf = new KdfParameters(header.Kdf, header.MemoryKiB, header.Iterations, header.Parallelism, Convert.FromBase64String(header.Salt));
            try { kdf.Validate(); }
            catch (CryptographicException ex) { throw new BackupIntegrityException("The backup file's header is damaged or was altered.", ex); }
            if (header.ChunkSize is < 4096 or > 16 * 1024 * 1024) throw new BackupIntegrityException("The backup file's header is damaged or was altered.");

            var (streamKey, wrapKey) = await Task.Run(() => DeriveKeys(password, kdf));
            using (streamKey)
            using (wrapKey)
            {
                await Task.Run(() =>
                {
                    using var fs = File.OpenRead(path);
                    fs.Position = payloadOffset;
                    using var dec = new AeadChunkReader(fs, streamKey.Span, SHA256.HashData(headerBytes), header.ChunkSize);
                    using var outFs = new FileStream(plainZip, FileMode.CreateNew, FileAccess.Write);
                    dec.CopyTo(outFs);
                });

                Manifest manifest;
                try
                {
                    using var zip = ZipFile.OpenRead(plainZip);
                    var entry = zip.GetEntry("manifest.json") ?? throw new BackupIntegrityException("The backup has no manifest.");
                    using (var ms = entry.Open()) manifest = JsonSerializer.Deserialize<Manifest>(ms, Json) ?? throw new BackupIntegrityException("The backup manifest is empty.");
                    if (manifest.FormatVersion > FormatVersion) throw new WorkspaceException("This backup was made by a newer version of BerthPaisa. Update the app to restore it.");
                    foreach (var e in zip.Entries.Where(e => e.FullName != "manifest.json"))
                    {
                        // Only the expected names are extracted, and only directly under the staging folder (no traversal).
                        var name = e.FullName.Replace('\\', '/');
                        var ok = name == "workspace.db" || (name.StartsWith("attachments/", StringComparison.Ordinal) && name.EndsWith(".bin", StringComparison.Ordinal)
                                                             && name.Count(ch => ch == '/') == 1 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _));
                        if (!ok || !manifest.Files.ContainsKey(name)) throw new BackupIntegrityException("The backup contains an unexpected file.");
                        var dest = Path.Combine(staging, name.Replace('/', Path.DirectorySeparatorChar));
                        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        e.ExtractToFile(dest);
                    }
                }
                catch (InvalidDataException ex) { throw new BackupIntegrityException("The backup contents are damaged.", ex); }
                catch (JsonException ex) { throw new BackupIntegrityException("The backup manifest is damaged.", ex); }
                File.Delete(plainZip);

                foreach (var (name, hash) in manifest.Files)
                {
                    var f = Path.Combine(staging, name.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(f) || !string.Equals(Sha256File(f), hash, StringComparison.OrdinalIgnoreCase))
                        throw new BackupIntegrityException("A file inside the backup doesn't match its checksum.");
                }

                SecretKey dek;
                try { dek = SecretKey.FromBytes(Aead.Open(wrapKey.Span, Convert.FromBase64String(manifest.SealedDataKey), DekAad(manifest.WorkspaceId))); }
                catch (Exception ex) when (ex is CryptographicException or FormatException) { throw new BackupIntegrityException("The backup's data key could not be unwrapped.", ex); }

                try
                {
                    using var dbKey = Subkeys.Derive(dek, manifest.WorkspaceId, Subkeys.Database);
                    using var c = EncryptedDatabase.OpenKeyed(Path.Combine(staging, "workspace.db"), dbKey, SqliteOpenMode.ReadOnly);
                    if (EncryptedDatabase.IntegrityCheck(c, quick: false).Count > 0) throw new BackupIntegrityException("The database inside the backup failed its integrity check.");
                    var counts = CheckpointStore.TableCounts(c);
                    if (!manifest.TableCounts.All(kv => counts.GetValueOrDefault(kv.Key, -1) == kv.Value)) throw new BackupIntegrityException("The database inside the backup doesn't match its manifest.");
                    var supported = MigrationRunner.FromEmbeddedResources().LatestVersion;
                    if (manifest.SchemaVersion > supported) throw new WorkspaceException($"This backup uses schema version {manifest.SchemaVersion}; this app supports up to {supported}. Update BerthPaisa to restore it.");
                    SqliteConnection.ClearAllPools();
                    var info = new BackupInfo(manifest.WorkspaceId, manifest.WorkspaceName, manifest.CreatedUtc, manifest.AppVersion, manifest.SchemaVersion,
                        counts.GetValueOrDefault("transactions"), counts.GetValueOrDefault("accounts"), manifest.Files.Count(f => f.Key.StartsWith("attachments/", StringComparison.Ordinal)),
                        store.Exists(manifest.WorkspaceId));
                    return new StagedBackup(staging, manifest, dek, info);
                }
                catch (WrongKeyOrCorruptException ex)
                {
                    dek.Dispose();
                    throw new BackupIntegrityException("The database inside the backup could not be opened.", ex);
                }
                catch
                {
                    dek.Dispose();
                    throw;
                }
            }
        }
        catch
        {
            DeleteDir(staging);
            throw;
        }
    }

    private static Header ReadHeader(string path, out byte[] headerBytes, out long payloadOffset)
    {
        using var fs = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[8];
        if (fs.ReadAtLeast(magic, 8, false) < 8 || !magic.SequenceEqual(Magic)) throw new BackupIntegrityException("This isn't a BerthPaisa backup file.");
        Span<byte> v = stackalloc byte[2];
        fs.ReadExactly(v);
        if (BitConverter.ToUInt16(v) > FormatVersion) throw new WorkspaceException("This backup was made by a newer version of BerthPaisa. Update the app to restore it.");
        Span<byte> len = stackalloc byte[4];
        fs.ReadExactly(len);
        var n = BitConverter.ToInt32(len);
        if (n is <= 0 or > 4096) throw new BackupIntegrityException("The backup file's header is damaged.");
        headerBytes = new byte[n];
        fs.ReadExactly(headerBytes);
        payloadOffset = fs.Position;
        try { return JsonSerializer.Deserialize<Header>(headerBytes, Json) ?? throw new BackupIntegrityException("The backup file's header is damaged."); }
        catch (JsonException ex) { throw new BackupIntegrityException("The backup file's header is damaged.", ex); }
    }

    // ============================== Restore ==============================

    /// <summary>Adds the backup as a workspace on this device with a new password. Returns the new recovery key (shown once).</summary>
    public WorkspaceCreated RestoreAsNew(StagedBackup staged, string newPassword)
    {
        if (staged.Info.ExistsOnThisDevice) throw new WorkspaceException("This workspace already exists here. Unlock it and use Settings → Backup → Restore to replace it.");
        var created = store.InstallRestored(staged.Manifest.WorkspaceId, staged.Manifest.WorkspaceName, staged.DataKey, newPassword, staged.DatabasePath,
            Directory.Exists(staged.AttachmentsPath) ? staged.AttachmentsPath : null);
        log.Info("backup.restored", ("mode", "new"));
        return created;
    }

    /// <summary>
    /// Replaces an existing workspace's database and attachments with the backup's. The workspace must be locked, and
    /// <paramref name="currentDataKey"/> (unwrapped with its password) must match the backup's key. The current files are moved to
    /// quarantine first and put back if anything fails. A pre-restore checkpoint of the current database is kept as well.
    /// </summary>
    public void ReplaceExisting(StagedBackup staged, Guid workspaceId, SecretKey currentDataKey)
    {
        if (staged.Manifest.WorkspaceId != workspaceId) throw new WorkspaceException("This backup belongs to a different workspace.");
        if (!CryptographicOperations.FixedTimeEquals(staged.DataKey.Span, currentDataKey.Span))
            throw new WorkspaceException("This backup's key doesn't match the workspace. Restore it as a new workspace instead.");
        var paths = store.PathsFor(workspaceId);
        using var dbKey = Subkeys.Derive(currentDataKey, workspaceId, Subkeys.Database);

        // Keep a checkpoint of what is being replaced (in addition to the quarantine copy).
        if (File.Exists(paths.Database))
        {
            try
            {
                using var cur = EncryptedDatabase.OpenKeyed(paths.Database, dbKey, SqliteOpenMode.ReadWrite);
                new CheckpointStore(paths.Checkpoints).Create(cur, dbKey, "pre-restore", MigrationRunner.CurrentVersion(cur));
            }
            catch (Exception ex) when (ex is SqliteException or WrongKeyOrCorruptException or InvalidOperationException)
            {
                log.Warn("backup.restore.precheckpoint-skipped", ("errorType", ex.GetType().Name));   // a damaged current DB is exactly when restore is needed
            }
            SqliteConnection.ClearAllPools();
        }

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        var quarantinedAttachments = Path.Combine(paths.Quarantine, stamp + "-attachments");
        var movedAttachments = false;
        try
        {
            if (Directory.Exists(paths.Attachments))
            {
                Directory.CreateDirectory(paths.Quarantine);
                Directory.Move(paths.Attachments, quarantinedAttachments);
                movedAttachments = true;
            }
            if (Directory.Exists(staged.AttachmentsPath))
            {
                Directory.CreateDirectory(paths.Attachments);
                foreach (var f in Directory.EnumerateFiles(staged.AttachmentsPath, "*.bin")) File.Copy(f, Path.Combine(paths.Attachments, Path.GetFileName(f)));
            }
            recovery.ReplaceDatabase(paths, staged.DatabasePath, dbKey, "restore-backup");
            log.Info("backup.restored", ("mode", "replace"));
        }
        catch
        {
            if (movedAttachments)
            {
                try { if (Directory.Exists(paths.Attachments)) Directory.Delete(paths.Attachments, recursive: true); } catch (IOException) { }
                Directory.Move(quarantinedAttachments, paths.Attachments);
            }
            throw;
        }
    }
}
