// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BerthPaisa.Application.Documents;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.IO;
using BerthPaisa.Infrastructure.Workspaces;
using Dapper;
using static BerthPaisa.Infrastructure.Persistence.Db;

namespace BerthPaisa.Infrastructure.Persistence.Repositories;

/// <summary>
/// Metadata in the encrypted database; content in attachments/&lt;id&gt;.bin sealed with AES-256-GCM under the workspace attachment subkey.
/// The AAD binds each file to its workspace and attachment id, so files can't be swapped or replayed between records.
/// A SHA-256 of the plaintext is stored and re-checked on read.
/// </summary>
public sealed class SqliteAttachmentStore : IAttachmentStore
{
    private readonly WorkspaceSession _s;

    public SqliteAttachmentStore(WorkspaceSession session)
    {
        Init();
        _s = session;
    }

    private string BlobPath(Guid id) => Path.Combine(_s.Paths.Attachments, id.ToString("N") + ".bin");
    private byte[] Aad(Guid id) => Encoding.UTF8.GetBytes($"berthpaisa/attachment/v1/{_s.Summary.Id:D}/{id:D}");

    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string ProfileId { get; set; } = "";
        public string? TransactionId { get; set; }
        public string? AccountId { get; set; }
        public string FileName { get; set; } = "";
        public string Extension { get; set; } = "";
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = "";
        public string? Note { get; set; }
        public long? TaxYear { get; set; }
        public string CreatedUtc { get; set; } = "";
        public string? LinkedTo { get; set; }

        public Attachment ToDomain() => new(G(Id), G(ProfileId), GN(TransactionId), GN(AccountId), FileName, Extension, SizeBytes, Sha256, Note,
            TaxYear is null ? null : (int)TaxYear, DateTimeOffset.Parse(CreatedUtc, CultureInfo.InvariantCulture), LinkedTo);
    }

    private const string Select = """
        SELECT d.id, d.profile_id, d.transaction_id, d.account_id, d.file_name, d.extension, d.size_bytes, d.sha256, d.note, d.tax_year, d.created_utc,
               CASE WHEN t.id IS NOT NULL THEN t.date || ' · ' || coalesce(t.payee, 'Transaction') || CASE WHEN t.deleted_utc IS NOT NULL THEN ' (deleted)' ELSE '' END
                    WHEN a.id IS NOT NULL THEN a.name ELSE NULL END AS linked_to
        FROM attachments d LEFT JOIN transactions t ON t.id = d.transaction_id LEFT JOIN accounts a ON a.id = d.account_id
        """;

    public Task<IReadOnlyList<Attachment>> ListAsync(ProfileScope scope, Guid? transactionId = null) =>
        _s.RunAsync<IReadOnlyList<Attachment>>(c => c.Query<Row>(Select + " WHERE d.profile_id IN @ids" + (transactionId is null ? "" : " AND d.transaction_id = @tid") +
                " ORDER BY d.created_utc DESC", new { ids = Ids(scope.ProfileIds), tid = GN(transactionId) })
            .Select(r => r.ToDomain()).ToList());

    public Task<Attachment?> GetAsync(Guid id) =>
        _s.RunAsync(c => c.QueryFirstOrDefault<Row>(Select + " WHERE d.id = @id", new { id = G(id) })?.ToDomain());

    public async Task<Attachment> AddAsync(Guid profileId, string fileName, string extension, byte[] content, Guid? transactionId, Guid? accountId, string? note, int? taxYear)
    {
        var id = Guid.CreateVersion7();
        var sha = Convert.ToHexString(SHA256.HashData(content));
        Directory.CreateDirectory(_s.Paths.Attachments);
        var path = BlobPath(id);
        var sealedBytes = Aead.Seal(_s.AttachmentKey.Span, content, Aad(id));
        AtomicFile.WriteAllBytes(path, sealedBytes);
        try
        {
            await _s.TransactAsync((c, tx) =>
            {
                c.Execute("""
                    INSERT INTO attachments(id, profile_id, transaction_id, account_id, file_name, extension, size_bytes, sha256, note, tax_year, created_utc)
                    VALUES (@id, @pid, @tid, @aid, @name, @ext, @size, @sha, @note, @year, @now)
                    """, new { id = G(id), pid = G(profileId), tid = GN(transactionId), aid = GN(accountId), name = fileName, ext = extension, size = content.LongLength, sha, note, year = taxYear, now = Now() }, tx);
                SqliteLedgerStore.Audit(c, tx, profileId, "attachment", id.ToString(), "create", $"Document attached ({extension})");
                return true;
            });
        }
        catch
        {
            TryDelete(path);   // never leave an orphaned blob behind a failed insert
            throw;
        }
        return (await GetAsync(id))!;
    }

    public async Task<byte[]> ReadAsync(Guid id)
    {
        var a = await GetAsync(id) ?? throw new AttachmentIntegrityException("The document no longer exists.");
        var path = BlobPath(id);
        if (!File.Exists(path)) throw new AttachmentIntegrityException("The document's encrypted file is missing. Restore it from a backup.");
        var sealedBytes = await File.ReadAllBytesAsync(path);
        byte[] plain;
        try { plain = Aead.Open(_s.AttachmentKey.Span, sealedBytes, Aad(id)); }
        catch (CryptographicException ex) { throw new AttachmentIntegrityException("The document's encrypted file failed its integrity check and was not opened.", ex); }
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(plain)), a.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new AttachmentIntegrityException("The document's contents don't match the recorded checksum.");
        return plain;
    }

    public Task UpdateAsync(Guid id, string? note, int? taxYear) =>
        _s.RunAsync(c => c.Execute("UPDATE attachments SET note = @note, tax_year = @year WHERE id = @id", new { id = G(id), note, year = taxYear }));

    public async Task DeleteAsync(Guid id)
    {
        await _s.TransactAsync((c, tx) =>
        {
            var pid = c.QueryFirstOrDefault<string>("SELECT profile_id FROM attachments WHERE id = @id", new { id = G(id) }, tx);
            c.Execute("DELETE FROM attachments WHERE id = @id", new { id = G(id) }, tx);
            SqliteLedgerStore.Audit(c, tx, GN(pid), "attachment", id.ToString(), "delete", "Document deleted");
            return true;
        });
        TryDelete(BlobPath(id));
    }

    private static void TryDelete(string p)
    {
        try { File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
