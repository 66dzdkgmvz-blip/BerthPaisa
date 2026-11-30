// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BerthPaisa.Application.Security;
using BerthPaisa.Infrastructure.IO;

namespace BerthPaisa.Infrastructure.Crypto;

public sealed class InvalidCredentialException(string message) : Exception(message);

/// <summary>
/// The workspace key file (keys.json). It never contains the data-encryption key (DEK) in plaintext;
/// it holds independent envelopes, each able to unwrap the DEK:
///   password  — Argon2id(password) → AES-256-GCM
///   recovery  — Argon2id(recovery key) → AES-256-GCM
///   device    — platform protector (Windows Hello signature-derived KEK + DPAPI)
/// Each envelope's AAD binds it to the workspace id and envelope kind, so envelopes cannot be swapped between workspaces.
/// </summary>
public sealed class WorkspaceKeyring
{
    public const string FileFormat = "berthpaisa.keys";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private KeyFile _file;

    private WorkspaceKeyring(string path, KeyFile file)
    {
        _path = path;
        _file = file;
    }

    public Guid WorkspaceId => _file.WorkspaceId;
    public bool HasDeviceEnvelope => _file.Envelopes.Any(e => e.Kind == EnvelopeKind.Device);
    public string? DeviceMethod => _file.Envelopes.FirstOrDefault(e => e.Kind == EnvelopeKind.Device)?.Method;

    /// <summary>Creates a new keyring with a fresh DEK. Returns the DEK and the one-time recovery key.</summary>
    public static (WorkspaceKeyring Keyring, SecretKey DataKey, string RecoveryKey) Create(string path, Guid workspaceId, string password)
    {
        if (File.Exists(path)) throw new IOException("A key file already exists at this location.");
        var dek = SecretKey.Generate();
        var recovery = Crypto.RecoveryKey.Generate();
        var file = new KeyFile
        {
            Format = FileFormat,
            Version = FormatVersion,
            WorkspaceId = workspaceId,
            CreatedUtc = DateTimeOffset.UtcNow,
            Envelopes =
            [
                SecretEnvelope(EnvelopeKind.Password, password, dek, workspaceId),
                SecretEnvelope(EnvelopeKind.Recovery, Crypto.RecoveryKey.Normalize(recovery), dek, workspaceId),
            ],
        };
        var ring = new WorkspaceKeyring(path, file);
        ring.Save();
        return (ring, dek, recovery);
    }

    /// <summary>
    /// Creates a key file for an existing DEK (restoring a backup onto a new device): a new password envelope and a new recovery key.
    /// </summary>
    public static (WorkspaceKeyring Keyring, string RecoveryKey) CreateForExistingKey(string path, Guid workspaceId, SecretKey dek, string password)
    {
        if (File.Exists(path)) throw new IOException("A key file already exists at this location.");
        var recovery = Crypto.RecoveryKey.Generate();
        var file = new KeyFile
        {
            Format = FileFormat,
            Version = FormatVersion,
            WorkspaceId = workspaceId,
            CreatedUtc = DateTimeOffset.UtcNow,
            Envelopes =
            [
                SecretEnvelope(EnvelopeKind.Password, password, dek, workspaceId),
                SecretEnvelope(EnvelopeKind.Recovery, Crypto.RecoveryKey.Normalize(recovery), dek, workspaceId),
            ],
        };
        var ring = new WorkspaceKeyring(path, file);
        ring.Save();
        return (ring, recovery);
    }

    public static WorkspaceKeyring Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > 256 * 1024) throw new InvalidDataException("Key file is unexpectedly large.");
        var file = JsonSerializer.Deserialize<KeyFile>(bytes, Json) ?? throw new InvalidDataException("Key file is empty.");
        if (file.Format != FileFormat) throw new InvalidDataException("Not a BerthPaisa key file.");
        if (file.Version > FormatVersion) throw new InvalidDataException("This key file was created by a newer version of BerthPaisa.");
        return new WorkspaceKeyring(path, file);
    }

    public SecretKey UnlockWithPassword(string password) => UnlockSecret(EnvelopeKind.Password, password, "The password is incorrect.");

    public SecretKey UnlockWithRecoveryKey(string recoveryKey)
    {
        if (!Crypto.RecoveryKey.IsWellFormed(recoveryKey))
            throw new InvalidCredentialException("The recovery key should be 32 characters (8 groups of 4).");
        return UnlockSecret(EnvelopeKind.Recovery, Crypto.RecoveryKey.Normalize(recoveryKey), "The recovery key is incorrect.");
    }

    public async Task<SecretKey> UnlockWithDeviceAsync(IDeviceKeyProtector protector, CancellationToken ct = default)
    {
        var env = _file.Envelopes.FirstOrDefault(e => e.Kind == EnvelopeKind.Device && e.Method == protector.MethodId)
                  ?? throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "Device unlock is not set up for this workspace.");
        var raw = await protector.UnprotectAsync(WorkspaceId, new DeviceKeyBlob(env.Method!, env.Data!), ct);
        try { return SecretKey.FromBytes(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    /// <summary>Re-wraps the DEK under a new password. Requires the already-unlocked DEK.</summary>
    public void ChangePassword(SecretKey dek, string newPassword)
    {
        Replace(EnvelopeKind.Password, SecretEnvelope(EnvelopeKind.Password, newPassword, dek, WorkspaceId));
    }

    /// <summary>Replaces the recovery envelope; the previous recovery key stops working.</summary>
    public string RegenerateRecoveryKey(SecretKey dek)
    {
        var recovery = Crypto.RecoveryKey.Generate();
        Replace(EnvelopeKind.Recovery, SecretEnvelope(EnvelopeKind.Recovery, Crypto.RecoveryKey.Normalize(recovery), dek, WorkspaceId));
        return recovery;
    }

    public async Task EnableDeviceUnlockAsync(SecretKey dek, IDeviceKeyProtector protector, CancellationToken ct = default)
    {
        var blob = await protector.ProtectAsync(WorkspaceId, dek.Span.ToArray(), ct);
        Replace(EnvelopeKind.Device, new Envelope { Kind = EnvelopeKind.Device, Method = blob.MethodId, Data = new(blob.Data) });
    }

    public async Task DisableDeviceUnlockAsync(IDeviceKeyProtector protector, CancellationToken ct = default)
    {
        _file.Envelopes.RemoveAll(e => e.Kind == EnvelopeKind.Device);
        Save();
        await protector.RemoveAsync(WorkspaceId, ct);
    }

    private SecretKey UnlockSecret(string kind, string secret, string failureMessage)
    {
        var env = _file.Envelopes.FirstOrDefault(e => e.Kind == kind) ?? throw new InvalidDataException($"The key file has no {kind} envelope.");
        var kdf = env.Kdf!.ToParameters();
        using var kek = PasswordKdf.Derive(secret, kdf);
        try
        {
            var dek = Aead.Open(kek.Span, Convert.FromBase64String(env.Sealed!), Aad(WorkspaceId, kind));
            try { return SecretKey.FromBytes(dek); }
            finally { CryptographicOperations.ZeroMemory(dek); }
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidCredentialException(failureMessage);
        }
    }

    private static Envelope SecretEnvelope(string kind, string secret, SecretKey dek, Guid workspaceId)
    {
        var kdf = KdfParameters.NewArgon2id();
        using var kek = PasswordKdf.Derive(secret, kdf);
        return new Envelope
        {
            Kind = kind,
            Kdf = KdfDto.From(kdf),
            Sealed = Convert.ToBase64String(Aead.Seal(kek.Span, dek.Span, Aad(workspaceId, kind))),
        };
    }

    internal static byte[] Aad(Guid workspaceId, string kind) => Encoding.UTF8.GetBytes($"berthpaisa/keys/v1/{workspaceId:D}/{kind}");

    private void Replace(string kind, Envelope envelope)
    {
        _file.Envelopes.RemoveAll(e => e.Kind == kind);
        _file.Envelopes.Add(envelope);
        Save();
    }

    private void Save() => AtomicFile.WriteAllBytes(_path, JsonSerializer.SerializeToUtf8Bytes(_file, Json));

    private static class EnvelopeKind
    {
        public const string Password = "password";
        public const string Recovery = "recovery";
        public const string Device = "device";
    }

    private sealed class KeyFile
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public Guid WorkspaceId { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public List<Envelope> Envelopes { get; set; } = [];
    }

    private sealed class Envelope
    {
        public string Kind { get; set; } = "";
        public KdfDto? Kdf { get; set; }
        public string? Sealed { get; set; }
        public string? Method { get; set; }
        public Dictionary<string, string>? Data { get; set; }
    }

    private sealed class KdfDto
    {
        public string Algorithm { get; set; } = "";
        public int MemoryKiB { get; set; }
        public int Iterations { get; set; }
        public int Parallelism { get; set; }
        public string Salt { get; set; } = "";

        public static KdfDto From(KdfParameters p) => new()
        {
            Algorithm = p.Algorithm, MemoryKiB = p.MemoryKiB, Iterations = p.Iterations, Parallelism = p.Parallelism,
            Salt = Convert.ToBase64String(p.Salt),
        };

        public KdfParameters ToParameters() => new(Algorithm, MemoryKiB, Iterations, Parallelism, Convert.FromBase64String(Salt));
    }
}
