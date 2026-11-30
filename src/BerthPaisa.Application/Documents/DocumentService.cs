// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Application.Documents;

public sealed record Attachment(Guid Id, Guid ProfileId, Guid? TransactionId, Guid? AccountId, string FileName, string Extension, long SizeBytes,
    string Sha256, string? Note, int? TaxYear, DateTimeOffset CreatedUtc, string? LinkedTo);

/// <summary>Encrypted document storage port. Content is encrypted at rest; the store verifies integrity on every read.</summary>
public interface IAttachmentStore
{
    Task<IReadOnlyList<Attachment>> ListAsync(ProfileScope scope, Guid? transactionId = null);
    Task<Attachment?> GetAsync(Guid id);
    Task<Attachment> AddAsync(Guid profileId, string fileName, string extension, byte[] content, Guid? transactionId, Guid? accountId, string? note, int? taxYear);
    /// <summary>Decrypts and verifies the content. Throws <see cref="AttachmentIntegrityException"/> if it was altered or the key is wrong.</summary>
    Task<byte[]> ReadAsync(Guid id);
    Task UpdateAsync(Guid id, string? note, int? taxYear);
    Task DeleteAsync(Guid id);
}

public sealed class AttachmentIntegrityException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Document attachments (threat model T7): extension allow-list, 25 MB cap, content-signature check, internal file names,
/// sanitized display names. The app never executes or renders attachments itself.
/// </summary>
public sealed class DocumentService(ILedgerStore ledger, IAttachmentStore store)
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public static readonly IReadOnlyList<string> AllowedExtensions = [".pdf", ".png", ".jpg", ".jpeg", ".heic", ".txt", ".csv", ".xlsx", ".docx"];

    public IAttachmentStore Store { get; } = store;

    public async Task<Attachment> AddAsync(Guid profileId, string fileName, byte[] content, Guid? transactionId = null, Guid? accountId = null, string? note = null, int? taxYear = null)
    {
        var name = SafeFileName(fileName);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var errors = Validate(ext, content);
        if (note?.Length > 500) errors.Add("Keep the note under 500 characters.");
        if (taxYear is < 1900 or > 2200) errors.Add("Enter a four-digit tax year.");
        if (transactionId is Guid tid)
        {
            var t = await ledger.TransactionAsync(tid);
            if (t is null || t.ProfileId != profileId) errors.Add("The transaction does not belong to this profile.");
        }
        if (accountId is Guid aid)
        {
            var a = await ledger.AccountAsync(aid);
            if (a is null || a.ProfileId != profileId) errors.Add("The account does not belong to this profile.");
        }
        if (errors.Count > 0) throw new ValidationException(errors);
        return await Store.AddAsync(profileId, name, ext, content, transactionId, accountId, Clean(note), taxYear);
    }

    public static List<string> Validate(string ext, byte[] content)
    {
        var e = new List<string>();
        if (!AllowedExtensions.Contains(ext)) e.Add($"This file type can't be attached. Allowed: {string.Join(", ", AllowedExtensions)}.");
        else if (content.Length == 0) e.Add("The file is empty.");
        else if (content.Length > MaxBytes) e.Add("Attachments can be at most 25 MB.");
        else if (!SignatureMatches(ext, content)) e.Add("The file's contents don't match its type. It was not attached.");
        return e;
    }

    /// <summary>Checks the leading bytes match the claimed type, so a renamed executable or script is refused.</summary>
    public static bool SignatureMatches(string ext, ReadOnlySpan<byte> b) => ext switch
    {
        ".pdf" => b.StartsWith("%PDF-"u8),
        ".png" => b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        ".jpg" or ".jpeg" => b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        ".heic" => b.Length >= 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8),
        ".xlsx" or ".docx" => b.StartsWith("PK\u0003\u0004"u8),
        ".txt" or ".csv" => !b[..Math.Min(b.Length, 8192)].Contains((byte)0) && !b.StartsWith("MZ"u8),
        _ => false,
    };

    /// <summary>Display/export name only: no directories, no reserved or control characters, bounded length.</summary>
    public static string SafeFileName(string fileName)
    {
        var n = fileName.Replace('\\', '/').Split('/').Last();
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '|', '?', '*']).ToHashSet();
        var sb = new StringBuilder();
        foreach (var ch in n) sb.Append(char.IsControl(ch) || invalid.Contains(ch) ? '_' : ch);
        var s = sb.ToString().Trim().TrimEnd('.');
        var stem = Path.GetFileNameWithoutExtension(s);
        if (stem.Length == 0 || IsReserved(stem)) s = "document" + Path.GetExtension(s);
        if (s.Length > 200) s = s[..(200 - Path.GetExtension(s).Length)] + Path.GetExtension(s);
        return s;
    }

    private static bool IsReserved(string stem) =>
        stem.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && char.IsAsciiDigit(stem[3]));

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
