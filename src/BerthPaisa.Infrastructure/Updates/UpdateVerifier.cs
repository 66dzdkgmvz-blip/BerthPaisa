// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BerthPaisa.Infrastructure.Updates;

public sealed class UpdateVerificationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The signed statement about a release. All fields are covered by the signature.</summary>
public sealed record UpdateManifest(string Product, string Version, DateTimeOffset Published, string PackageUrl, string PackageSha256, long PackageSize,
    string PackageFileName, string? MinimumVersion, string? Notes);

public sealed record UpdateCheck(bool Available, UpdateManifest? Manifest, string Message);

/// <summary>
/// Update checks (threat model T14). The update source serves a JSON envelope { keyId, manifest (base64 UTF-8 JSON), signature (base64) }.
/// The signature is ECDSA P-256 / SHA-256 (IEEE P1363) over the exact manifest bytes, checked against public keys compiled into the app.
/// A package is accepted only over HTTPS, within the size limit, and when its SHA-256 matches the signed manifest.
/// Nothing is checked or downloaded automatically, and nothing is installed without the user starting it.
/// </summary>
public sealed class UpdateVerifier
{
    public const long MaxPackageBytes = 500L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Trusted release-signing public keys (SubjectPublicKeyInfo, base64). The matching private key is kept offline by the publisher and
    /// is never in this repository (see docs/RELEASE.md). Rotating keys means shipping a release that trusts the new key first.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TrustedKeys = new Dictionary<string, string>
    {
        ["bp-release-2026-1"] = ReleaseKeys.Primary,
    };

    private readonly HttpClient _http;
    private readonly IReadOnlyDictionary<string, string> _keys;

    public UpdateVerifier(HttpMessageHandler? handler = null, IReadOnlyDictionary<string, string>? trustedKeys = null)
    {
        handler ??= new SocketsHttpHandler { UseCookies = false, Credentials = null, AllowAutoRedirect = true, MaxAutomaticRedirections = 3 };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BerthPaisa-Updater/1.0");
        _keys = trustedKeys ?? TrustedKeys;
    }

    private sealed class Envelope
    {
        public string KeyId { get; set; } = "";
        public string Manifest { get; set; } = "";
        public string Signature { get; set; } = "";
    }

    /// <summary>Verifies a signed envelope and returns its manifest. Throws <see cref="UpdateVerificationException"/> on any failure.</summary>
    public UpdateManifest Verify(string envelopeJson)
    {
        Envelope env;
        try { env = JsonSerializer.Deserialize<Envelope>(envelopeJson, Json) ?? throw new UpdateVerificationException("The update information is empty."); }
        catch (JsonException ex) { throw new UpdateVerificationException("The update information is not in the expected format.", ex); }
        if (!_keys.TryGetValue(env.KeyId, out var keyB64)) throw new UpdateVerificationException("The update was signed with a key this version doesn't trust.");
        byte[] manifestBytes, signature;
        try
        {
            manifestBytes = Convert.FromBase64String(env.Manifest);
            signature = Convert.FromBase64String(env.Signature);
        }
        catch (FormatException ex) { throw new UpdateVerificationException("The update information is damaged.", ex); }
        using (var ecdsa = ECDsa.Create())
        {
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(keyB64), out _);
            if (!ecdsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new UpdateVerificationException("The update's signature is not valid. It was not downloaded.");
        }
        UpdateManifest m;
        try { m = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, Json) ?? throw new UpdateVerificationException("The update manifest is empty."); }
        catch (JsonException ex) { throw new UpdateVerificationException("The update manifest is damaged.", ex); }
        if (m.Product != "BerthPaisa") throw new UpdateVerificationException("The update is for a different product.");
        if (!System.Version.TryParse(m.Version, out _)) throw new UpdateVerificationException("The update has an invalid version.");
        if (!Uri.TryCreate(m.PackageUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) throw new UpdateVerificationException("The update package must be served over HTTPS.");
        if (m.PackageSize is <= 0 or > MaxPackageBytes) throw new UpdateVerificationException("The update package size is not acceptable.");
        if (m.PackageSha256.Length != 64 || !m.PackageSha256.All(Uri.IsHexDigit)) throw new UpdateVerificationException("The update package checksum is invalid.");
        // Reject separators of every platform explicitly: on macOS/Linux Path.GetFileName does not treat '\' as a separator.
        var safeName = Path.GetFileName(m.PackageFileName);
        if (safeName != m.PackageFileName || safeName.IndexOfAny(['/', '\\', ':']) >= 0 || safeName.Contains("..", StringComparison.Ordinal)
            || safeName.Length is 0 or > 120 || !(safeName.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || safeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new UpdateVerificationException("The update package name is not acceptable.");
        return m;
    }

    public static bool IsNewer(string candidate, string current) =>
        System.Version.TryParse(candidate, out var a) && System.Version.TryParse(current, out var b) && a > b;

    /// <summary>Fetches and verifies the signed manifest from an HTTPS source the user configured.</summary>
    public async Task<UpdateCheck> CheckAsync(Uri source, string currentVersion, CancellationToken ct)
    {
        if (source.Scheme != Uri.UriSchemeHttps) throw new UpdateVerificationException("The update source must use HTTPS.");
        using var resp = await _http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode != HttpStatusCode.OK) throw new UpdateVerificationException($"The update source responded with HTTP {(int)resp.StatusCode}.");
        if (resp.Content.Headers.ContentLength > 64 * 1024) throw new UpdateVerificationException("The update information is too large.");
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (text.Length > 64 * 1024) throw new UpdateVerificationException("The update information is too large.");
        var m = Verify(text);
        if (m.MinimumVersion is not null && System.Version.TryParse(m.MinimumVersion, out var min) && System.Version.TryParse(currentVersion, out var cur) && cur < min)
            return new UpdateCheck(false, m, $"Version {m.Version} needs version {m.MinimumVersion} or later installed first.");
        return IsNewer(m.Version, currentVersion)
            ? new UpdateCheck(true, m, $"Version {m.Version} is available (signed and verified).")
            : new UpdateCheck(false, m, $"You have the latest version ({currentVersion}).");
    }

    /// <summary>Downloads the package to <paramref name="directory"/> and checks its size and SHA-256 against the signed manifest.</summary>
    public async Task<string> DownloadAsync(UpdateManifest m, string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var dest = Path.Combine(directory, m.PackageFileName);
        var temp = dest + ".partial";
        try
        {
            using var resp = await _http.GetAsync(new Uri(m.PackageUrl), HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode != HttpStatusCode.OK) throw new UpdateVerificationException($"The download failed (HTTP {(int)resp.StatusCode}).");
            await using (var input = await resp.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    total += n;
                    if (total > m.PackageSize) throw new UpdateVerificationException("The download is larger than the signed size.");
                    sha.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                if (total != m.PackageSize) throw new UpdateVerificationException("The download is incomplete.");
                if (!string.Equals(Convert.ToHexString(sha.GetHashAndReset()), m.PackageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateVerificationException("The downloaded package doesn't match the signed checksum. It was discarded.");
            }
            File.Move(temp, dest, overwrite: true);
            return dest;
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>Publisher tool: signs a manifest with a P-256 private key (PKCS#8). Used by build/sign-update.ps1, never by the app at runtime.</summary>
    public static string Sign(UpdateManifest m, string keyId, byte[] pkcs8PrivateKey)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(m, Json);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8PrivateKey, out _);
        var sig = ecdsa.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.Serialize(new Envelope { KeyId = keyId, Manifest = Convert.ToBase64String(bytes), Signature = Convert.ToBase64String(sig) }, Json);
    }
}
