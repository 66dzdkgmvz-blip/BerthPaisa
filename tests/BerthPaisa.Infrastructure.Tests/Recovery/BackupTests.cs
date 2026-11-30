// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using BerthPaisa.Application.Documents;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Infrastructure.Backup;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.Infrastructure.Tests.Recovery;

public class BackupTests
{
    private const string BackupPassword = "a separate backup passphrase";
    private const string Marker = "PAYEE-MARKER-6612";
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nDOC-MARKER-1188\n%%EOF");
    private static KdfParameters FastKdf() => KdfParameters.NewArgon2id(memoryKiB: 16384, iterations: 1, parallelism: 1);

    private static BackupService Backups(TempDataRoot root) { var s = root.Store(); return new BackupService(s, new WorkspaceRecovery(s, root.Log), root.Log); }

    private static async Task<(LedgerFixture F, string Path, Guid AttachmentId)> MakeBackupAsync()
    {
        var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 3, 1), Amount = -42.10m, Payee = Marker });
        var docs = new DocumentService(f.Store, new SqliteAttachmentStore(f.Session));
        var a = await docs.AddAsync(me.Id, "receipt.pdf", Pdf);
        var path = Path.Combine(f.Root.Path, "household" + BackupService.Extension);
        var result = await Backups(f.Root).CreateAsync(f.Session, path, BackupPassword, "0.1.0", FastKdf());
        Assert.True(result.Verified);
        Assert.Equal(1, result.TransactionCount);
        Assert.Equal(1, result.AttachmentCount);
        Assert.False(File.Exists(path + ".partial"));
        Assert.False(Directory.Exists(Path.Combine(f.Root.Path, "staging")) && Directory.EnumerateFileSystemEntries(Path.Combine(f.Root.Path, "staging")).Any());
        return (f, path, a.Id);
    }

    [Fact]
    public async Task Backup_restores_on_a_new_device_with_a_new_password_and_keeps_documents()
    {
        var (f, path, attachmentId) = await MakeBackupAsync();
        await using var _ = f;
        using var other = new TempDataRoot();
        var copy = Path.Combine(other.Path, "copied.bpbackup");
        File.Copy(path, copy);
        var backups = Backups(other);

        using (var staged = await backups.OpenAsync(copy, BackupPassword))
        {
            Assert.Equal("Test", staged.Info.WorkspaceName);
            Assert.Equal(1, staged.Info.TransactionCount);
            Assert.Equal(1, staged.Info.AttachmentCount);
            Assert.False(staged.Info.ExistsOnThisDevice);
            Assert.Throws<WorkspaceException>(() => backups.RestoreAsNew(staged, "short"));
            var created = backups.RestoreAsNew(staged, "brand new device password");
            Assert.True(RecoveryKey.IsWellFormed(created.RecoveryKey));
            Assert.Equal(f.Session.Summary.Id, created.Workspace.Id);
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(other.Path, "staging")));

        var store = other.Store();
        await Assert.ThrowsAsync<UnlockFailedException>(() => store.UnlockAsync(f.Session.Summary.Id, UnlockMethod.Password, LedgerFixture.Password));
        using var session = await store.UnlockAsync(f.Session.Summary.Id, UnlockMethod.Password, "brand new device password");
        var ledger = new SqliteLedgerStore(session);
        var me = (await ledger.ProfilesAsync()).Single();
        var rows = (await ledger.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(me.Id) })).Rows;
        Assert.Equal(Marker, Assert.Single(rows).Payee);
        Assert.Equal(Pdf, await new SqliteAttachmentStore(session).ReadAsync(attachmentId));

        // The same backup can't be added twice.
        using var again = await backups.OpenAsync(copy, BackupPassword);
        Assert.True(again.Info.ExistsOnThisDevice);
        Assert.Throws<WorkspaceException>(() => backups.RestoreAsNew(again, "brand new device password"));
    }

    [Fact]
    public async Task Backup_file_contains_no_plaintext_and_rejects_wrong_password_and_tampering()
    {
        var (f, path, _) = await MakeBackupAsync();
        await using var _ = f;
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        foreach (var secret in new[] { Marker, "DOC-MARKER", "Everyday Checking", "SQLite format", "%PDF", "manifest.json", "\"workspaceName\"" })
            Assert.DoesNotContain(secret, text);
        Assert.StartsWith("BPBACKUP", text);

        var backups = Backups(f.Root);
        await Assert.ThrowsAsync<BackupIntegrityException>(() => backups.OpenAsync(path, "not the backup password"));

        async Task Rejects(byte[] content)
        {
            var p = Path.Combine(f.Root.Path, Guid.NewGuid().ToString("N") + ".bpbackup");
            File.WriteAllBytes(p, content);
            await Assert.ThrowsAsync<BackupIntegrityException>(() => backups.OpenAsync(p, BackupPassword));
        }
        var flipped = (byte[])bytes.Clone();
        flipped[bytes.Length / 2] ^= 0x10;
        await Rejects(flipped);                                           // altered ciphertext
        await Rejects(bytes[..(bytes.Length - 40)]);                      // truncated
        await Rejects([.. bytes, 1, 2, 3, 4, 5, 6]);                      // data appended
        await Rejects(bytes[..^bytes.Length].Concat("BPBACKUQ"u8.ToArray()).Concat(bytes[8..]).ToArray());   // wrong magic
        var header = Encoding.Latin1.GetString(bytes);
        var i = header.IndexOf("\"salt\":\"", StringComparison.Ordinal) + 8;
        var saltTampered = (byte[])bytes.Clone();
        saltTampered[i] = (byte)(saltTampered[i] == (byte)'A' ? 'B' : 'A');
        await Rejects(saltTampered);                                      // header is bound into every chunk
        await Rejects(Encoding.ASCII.GetBytes("not a backup at all"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(f.Root.Path, "staging")));
        await Assert.ThrowsAsync<WorkspaceException>(() => backups.CreateAsync(f.Session, path, "short", "0.1.0", FastKdf()));
    }

    [Fact]
    public async Task Replacing_a_workspace_from_backup_quarantines_the_current_files_and_requires_its_key()
    {
        var (f, path, attachmentId) = await MakeBackupAsync();
        await using var _ = f;
        var id = f.Session.Summary.Id;
        var (me, checking) = ((await f.Store.ProfilesAsync()).Single(), (await f.Store.AccountsAsync(ProfileScope.Single((await f.Store.ProfilesAsync()).Single().Id))).First(a => a.Name == "Everyday Checking"));
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 3, 2), Amount = -9.99m, Payee = "After the backup" });
        await new SqliteAttachmentStore(f.Session).DeleteAsync(attachmentId);
        f.Session.Dispose();   // lock

        var backups = Backups(f.Root);
        var recovery = new WorkspaceRecovery(f.Root.Store(), f.Root.Log);
        using (var staged = await backups.OpenAsync(path, BackupPassword))
        {
            Assert.True(staged.Info.ExistsOnThisDevice);
            using var wrongKey = SecretKey.Generate();
            Assert.Throws<WorkspaceException>(() => backups.ReplaceExisting(staged, id, wrongKey));
            Assert.Throws<WorkspaceException>(() => backups.ReplaceExisting(staged, Guid.NewGuid(), wrongKey));
            using var dek = recovery.UnwrapKey(id, UnlockMethod.Password, LedgerFixture.Password);
            backups.ReplaceExisting(staged, id, dek);
        }

        using var session = await f.Root.Store().UnlockAsync(id, UnlockMethod.Password, LedgerFixture.Password);
        var rows = (await new SqliteLedgerStore(session).QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(me.Id) })).Rows;
        Assert.Equal(Marker, Assert.Single(rows).Payee);                  // the later transaction is gone
        Assert.Equal(Pdf, await new SqliteAttachmentStore(session).ReadAsync(attachmentId));   // the deleted document is back
        Assert.Contains(session.Checkpoints.List(), c => c.Reason == "pre-restore");
        var quarantine = session.Paths.Quarantine;
        Assert.Contains(Directory.GetFiles(quarantine, "workspace.db", SearchOption.AllDirectories), _ => true);
        Assert.Contains(File.ReadAllLines(session.Paths.RecoveryLog), l => l.Contains("restore-backup"));
    }
}
