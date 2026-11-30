// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Application.Security;

/// <summary>
/// Protects the workspace data-encryption key with a device-bound factor
/// (Windows Hello on Windows; Keychain/Secure Enclave on a future macOS build).
/// Implementations must make the factor cryptographically necessary for unwrapping,
/// not merely a UI confirmation.
/// </summary>
public interface IDeviceKeyProtector
{
    string MethodId { get; }
    string DisplayName { get; }
    Task<DeviceAvailability> GetAvailabilityAsync(CancellationToken ct = default);
    Task<DeviceKeyBlob> ProtectAsync(Guid workspaceId, ReadOnlyMemory<byte> dataKey, CancellationToken ct = default);
    Task<byte[]> UnprotectAsync(Guid workspaceId, DeviceKeyBlob blob, CancellationToken ct = default);
    Task RemoveAsync(Guid workspaceId, CancellationToken ct = default);
}

public enum DeviceAvailability { Available, NotConfigured, Unsupported }

public enum DeviceFailure { Cancelled, NotAvailable, KeyMissing, UnstableSignature, Failed }

/// <summary>Opaque, serializable device envelope. Contains no plaintext key material.</summary>
public sealed record DeviceKeyBlob(string MethodId, IReadOnlyDictionary<string, string> Data);

public sealed class DeviceKeyProtectorException(DeviceFailure reason, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public DeviceFailure Reason { get; } = reason;
}

/// <summary>Used where no device factor exists (tests, unsupported hardware, future platforms).</summary>
public sealed class NoDeviceKeyProtector : IDeviceKeyProtector
{
    public string MethodId => "none";
    public string DisplayName => "Not available";
    public Task<DeviceAvailability> GetAvailabilityAsync(CancellationToken ct = default) => Task.FromResult(DeviceAvailability.Unsupported);
    public Task<DeviceKeyBlob> ProtectAsync(Guid workspaceId, ReadOnlyMemory<byte> dataKey, CancellationToken ct = default) =>
        throw new DeviceKeyProtectorException(DeviceFailure.NotAvailable, "No device protection is available.");
    public Task<byte[]> UnprotectAsync(Guid workspaceId, DeviceKeyBlob blob, CancellationToken ct = default) =>
        throw new DeviceKeyProtectorException(DeviceFailure.NotAvailable, "No device protection is available.");
    public Task RemoveAsync(Guid workspaceId, CancellationToken ct = default) => Task.CompletedTask;
}
