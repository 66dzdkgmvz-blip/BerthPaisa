// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Security.Cryptography;
using BerthPaisa.Application.Security;
using BerthPaisa.Infrastructure.Crypto;
using BerthPaisa.Infrastructure.Diagnostics;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.Infrastructure.Tests;

/// <summary>Creates an isolated data root per test and deletes it afterwards.</summary>
public sealed class TempDataRoot : IDisposable
{
    public TempDataRoot()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "berthpaisa-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Log = new AppLog(System.IO.Path.Combine(Path, "logs"));
    }

    public string Path { get; }
    public AppLog Log { get; }

    public WorkspaceStore Store(IDeviceKeyProtector? device = null) => new(Path, device ?? new NoDeviceKeyProtector(), Log);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Test double for a device factor: a per-instance secret acts as the "device". A second instance
/// (a different "device") cannot unwrap envelopes produced by the first.
/// </summary>
public sealed class FakeDeviceProtector : IDeviceKeyProtector
{
    private readonly byte[] _deviceSecret = RandomNumberGenerator.GetBytes(32);
    public bool Cancel { get; set; }
    public string MethodId => "fake-device";
    public string DisplayName => "Fake device";
    public Task<DeviceAvailability> GetAvailabilityAsync(CancellationToken ct = default) => Task.FromResult(DeviceAvailability.Available);

    public Task<DeviceKeyBlob> ProtectAsync(Guid workspaceId, ReadOnlyMemory<byte> dataKey, CancellationToken ct = default)
    {
        var sealedKey = Aead.Seal(_deviceSecret, dataKey.Span, workspaceId.ToByteArray());
        return Task.FromResult(new DeviceKeyBlob(MethodId, new Dictionary<string, string> { ["blob"] = Convert.ToBase64String(sealedKey) }));
    }

    public Task<byte[]> UnprotectAsync(Guid workspaceId, DeviceKeyBlob blob, CancellationToken ct = default)
    {
        if (Cancel) throw new DeviceKeyProtectorException(DeviceFailure.Cancelled, "cancelled");
        try { return Task.FromResult(Aead.Open(_deviceSecret, Convert.FromBase64String(blob.Data["blob"]), workspaceId.ToByteArray())); }
        catch (AuthenticationTagMismatchException ex) { throw new DeviceKeyProtectorException(DeviceFailure.KeyMissing, "wrong device", ex); }
    }

    public Task RemoveAsync(Guid workspaceId, CancellationToken ct = default) => Task.CompletedTask;
}
