// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using BerthPaisa.Application.Security;
using BerthPaisa.Infrastructure.Crypto;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace BerthPaisa.Platform.Windows;

/// <summary>
/// Windows Hello device unlock.
///
/// Authentication and key protection are deliberately linked but distinct:
///  • A per-workspace Hello key pair (TPM-backed where the device has a TPM) is created with KeyCredentialManager.
///  • A random 32-byte challenge is signed by that key. Hello keys are RSA with PKCS#1 v1.5 padding, which is
///    deterministic, so the same challenge always yields the same signature — but only after the user passes
///    Windows Hello. Determinism is verified at enrollment; if it does not hold, enrollment is refused.
///  • KEK = HKDF-SHA256(signature, salt = challenge). The DEK is sealed with AES-256-GCM under the KEK,
///    and the sealed blob is additionally protected with DPAPI (CurrentUser) so it is bound to this Windows account.
///
/// The password and recovery key remain the portable factors. A Hello envelope only works on this device and account.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsHelloKeyProtector : IDeviceKeyProtector
{
    private const string Info = "berthpaisa/v1/windows-hello-kek";

    public string MethodId => "windows-hello";
    public string DisplayName => "Windows Hello";

    public async Task<DeviceAvailability> GetAvailabilityAsync(CancellationToken ct = default)
    {
        try
        {
            return await KeyCredentialManager.IsSupportedAsync() ? DeviceAvailability.Available : DeviceAvailability.NotConfigured;
        }
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException or TypeLoadException)
        {
            return DeviceAvailability.Unsupported;
        }
    }

    public async Task<DeviceKeyBlob> ProtectAsync(Guid workspaceId, ReadOnlyMemory<byte> dataKey, CancellationToken ct = default)
    {
        var name = CredentialName(workspaceId);
        KeyCredentialRetrievalResult created;
        using (HelloDialogFocus.Begin())
            created = await KeyCredentialManager.RequestCreateAsync(name, KeyCredentialCreationOption.ReplaceExisting);
        ThrowIfFailed(created.Status);

        var challenge = RandomNumberGenerator.GetBytes(32);
        var sig1 = await SignAsync(created.Credential, challenge);
        var sig2 = await SignAsync(created.Credential, challenge);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(sig1, sig2))
            {
                await RemoveAsync(workspaceId, ct);
                throw new DeviceKeyProtectorException(DeviceFailure.UnstableSignature,
                    "Windows Hello on this device does not produce a stable key, so it cannot be used to unlock the workspace. Use your password instead.");
            }
            using var kek = DeriveKek(sig1, challenge);
            var sealedKey = Aead.Seal(kek.Span, dataKey.Span, Aad(workspaceId));
            var dpapi = ProtectedData.Protect(sealedKey, workspaceId.ToByteArray(), DataProtectionScope.CurrentUser);
            return new DeviceKeyBlob(MethodId, new Dictionary<string, string>
            {
                ["credential"] = name,
                ["challenge"] = Convert.ToBase64String(challenge),
                ["blob"] = Convert.ToBase64String(dpapi),
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sig1);
            CryptographicOperations.ZeroMemory(sig2);
        }
    }

    public async Task<byte[]> UnprotectAsync(Guid workspaceId, DeviceKeyBlob blob, CancellationToken ct = default)
    {
        if (blob.MethodId != MethodId || !blob.Data.TryGetValue("challenge", out var ch) || !blob.Data.TryGetValue("blob", out var b))
            throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "The Windows Hello envelope is incomplete. Unlock with your password and set up Windows Hello again.");

        var opened = await KeyCredentialManager.OpenAsync(CredentialName(workspaceId));
        ThrowIfFailed(opened.Status);

        var challenge = Convert.FromBase64String(ch);
        var sig = await SignAsync(opened.Credential, challenge);
        try
        {
            byte[] sealedKey;
            try
            {
                sealedKey = ProtectedData.Unprotect(Convert.FromBase64String(b), workspaceId.ToByteArray(), DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException ex)
            {
                throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "Windows Hello unlock was set up under a different Windows account or device.", ex);
            }
            using var kek = DeriveKek(sig, challenge);
            try
            {
                return Aead.Open(kek.Span, sealedKey, Aad(workspaceId));
            }
            catch (AuthenticationTagMismatchException ex)
            {
                throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "The Windows Hello key changed (for example after a PIN reset). Unlock with your password and set up Windows Hello again.", ex);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sig);
        }
    }

    public async Task RemoveAsync(Guid workspaceId, CancellationToken ct = default)
    {
        try { await KeyCredentialManager.DeleteAsync(CredentialName(workspaceId)); }
        catch (Exception ex) when (ex is COMException or FileNotFoundException) { /* already absent */ }
    }

    private static async Task<byte[]> SignAsync(KeyCredential credential, byte[] challenge)
    {
        KeyCredentialOperationResult result;
        using (HelloDialogFocus.Begin())
            result = await credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge));
        ThrowIfFailed(result.Status);
        CryptographicBuffer.CopyToByteArray(result.Result, out var sig);
        return sig;
    }

    private static SecretKey DeriveKek(byte[] signature, byte[] challenge)
    {
        Span<byte> k = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, k, challenge, Encoding.UTF8.GetBytes(Info));
        try { return SecretKey.FromBytes(k); }
        finally { CryptographicOperations.ZeroMemory(k); }
    }

    private static byte[] Aad(Guid workspaceId) => Encoding.UTF8.GetBytes($"berthpaisa/device/v1/{workspaceId:D}");

    private static string CredentialName(Guid workspaceId) => $"BerthPaisa.Workspace.{workspaceId:N}";

    private static void ThrowIfFailed(KeyCredentialStatus status)
    {
        switch (status)
        {
            case KeyCredentialStatus.Success: return;
            case KeyCredentialStatus.UserCanceled:
                throw new DeviceKeyProtectorException(DeviceFailure.Cancelled, "Windows Hello was cancelled.");
            case KeyCredentialStatus.NotFound:
                throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "The Windows Hello key for this workspace was not found. Unlock with your password and set up Windows Hello again.");
            case KeyCredentialStatus.UserPrefersPassword:
                throw new DeviceKeyProtectorException(DeviceFailure.Cancelled, "Use your password to unlock.");
            case KeyCredentialStatus.SecurityDeviceLocked:
                throw new DeviceKeyProtectorException(DeviceFailure.NotAvailable, "The security device is locked. Try again later or use your password.");
            default:
                throw new DeviceKeyProtectorException(DeviceFailure.Failed, "Windows Hello could not complete the request.");
        }
    }
}

/// <summary>
/// Unpackaged desktop apps can see the Windows Hello prompt open behind their window.
/// While a request is pending, this brings the system credential dialog to the foreground.
/// </summary>
internal sealed partial class HelloDialogFocus : IDisposable
{
    private readonly CancellationTokenSource _cts = new();

    private HelloDialogFocus()
    {
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 50 && !token.IsCancellationRequested; i++)
            {
                var hwnd = FindWindowW("Credential Dialog Xaml Host", null);
                if (hwnd != 0)
                {
                    SetForegroundWindow(hwnd);
                    return;
                }
                try { await Task.Delay(100, token); } catch (TaskCanceledException) { return; }
            }
        }, token);
    }

    public static HelloDialogFocus Begin() => new();

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string? className, string? windowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
