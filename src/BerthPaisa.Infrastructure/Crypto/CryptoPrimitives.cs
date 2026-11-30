// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace BerthPaisa.Infrastructure.Crypto;

/// <summary>Key material that is pinned in memory and zeroed on dispose (best effort under a GC).</summary>
public sealed class SecretKey : IDisposable
{
    private readonly byte[] _bytes;
    private bool _disposed;

    private SecretKey(byte[] pinned) => _bytes = pinned;

    public static SecretKey Generate(int length = 32)
    {
        var k = GC.AllocateArray<byte>(length, pinned: true);
        RandomNumberGenerator.Fill(k);
        return new SecretKey(k);
    }

    /// <summary>Copies <paramref name="source"/> into pinned memory. Caller should zero its own copy.</summary>
    public static SecretKey FromBytes(ReadOnlySpan<byte> source)
    {
        var k = GC.AllocateArray<byte>(source.Length, pinned: true);
        source.CopyTo(k);
        return new SecretKey(k);
    }

    public ReadOnlySpan<byte> Span
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _bytes;
        }
    }

    public int Length => _bytes.Length;

    public void Dispose()
    {
        if (_disposed) return;
        CryptographicOperations.ZeroMemory(_bytes);
        _disposed = true;
    }
}

public sealed record KdfParameters(string Algorithm, int MemoryKiB, int Iterations, int Parallelism, byte[] Salt)
{
    public const string Argon2id = "argon2id";

    /// <summary>Default work factor: 64 MiB, 3 passes, 2 lanes (OWASP 2023+ guidance range).</summary>
    public static KdfParameters NewArgon2id(int memoryKiB = 65536, int iterations = 3, int parallelism = 2) =>
        new(Argon2id, memoryKiB, iterations, parallelism, RandomNumberGenerator.GetBytes(16));

    /// <summary>Rejects tampered parameters that would weaken the KDF or cause resource exhaustion.</summary>
    public void Validate()
    {
        if (Algorithm != Argon2id) throw new CryptographicException("Unsupported key-derivation algorithm.");
        if (MemoryKiB is < 16384 or > 1048576 || Iterations is < 1 or > 16 || Parallelism is < 1 or > 16 || Salt is not { Length: >= 16 and <= 64 })
            throw new CryptographicException("Key-derivation parameters are outside the permitted range.");
    }
}

public static class PasswordKdf
{
    public static SecretKey Derive(string secret, KdfParameters p)
    {
        p.Validate();
        var normalized = secret.Normalize(NormalizationForm.FormC);
        var bytes = Encoding.UTF8.GetBytes(normalized);
        try
        {
            using var argon = new Argon2id(bytes)
            {
                Salt = p.Salt,
                MemorySize = p.MemoryKiB,
                Iterations = p.Iterations,
                DegreeOfParallelism = p.Parallelism,
            };
            var raw = argon.GetBytes(32);
            try { return SecretKey.FromBytes(raw); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

/// <summary>AES-256-GCM sealing. Output layout: nonce(12) || ciphertext || tag(16).</summary>
public static class Aead
{
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static byte[] Seal(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        var output = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, TagSize);
        gcm.Encrypt(nonce, plaintext, output.AsSpan(NonceSize, plaintext.Length), output.AsSpan(NonceSize + plaintext.Length, TagSize), aad);
        return output;
    }

    /// <exception cref="AuthenticationTagMismatchException">Wrong key or tampered data.</exception>
    public static byte[] Open(ReadOnlySpan<byte> key, ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> aad)
    {
        if (sealedData.Length < NonceSize + TagSize) throw new CryptographicException("Sealed data is truncated.");
        var ctLen = sealedData.Length - NonceSize - TagSize;
        var plaintext = GC.AllocateArray<byte>(ctLen, pinned: true);
        using var gcm = new AesGcm(key, TagSize);
        gcm.Decrypt(sealedData[..NonceSize], sealedData.Slice(NonceSize, ctLen), sealedData[^TagSize..], plaintext, aad);
        return plaintext;
    }
}

/// <summary>Purpose-separated subkeys derived from the workspace data-encryption key.</summary>
public static class Subkeys
{
    public const string Database = "berthpaisa/v1/database";
    public const string Attachments = "berthpaisa/v1/attachments";

    public static SecretKey Derive(SecretKey dataKey, Guid workspaceId, string purpose)
    {
        Span<byte> raw = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, dataKey.Span, raw, workspaceId.ToByteArray(), Encoding.UTF8.GetBytes(purpose));
        try { return SecretKey.FromBytes(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
}

/// <summary>
/// 160-bit recovery key rendered in Crockford Base32 as 8 groups of 4 characters.
/// Input is normalised so users can type it with or without dashes and confusable letters.
/// </summary>
public static class RecoveryKey
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        var sb = new StringBuilder(39);
        int buffer = 0, bits = 0, n = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                if (n > 0 && n % 4 == 0) sb.Append('-');
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
                n++;
            }
        }
        CryptographicOperations.ZeroMemory(bytes);
        return sb.ToString();
    }

    public static string Normalize(string input)
    {
        var sb = new StringBuilder(32);
        foreach (var ch in input.ToUpperInvariant())
        {
            var c = ch switch { 'O' => '0', 'I' or 'L' => '1', _ => ch };
            if (Alphabet.Contains(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    public static bool IsWellFormed(string input) => Normalize(input).Length == 32;
}
