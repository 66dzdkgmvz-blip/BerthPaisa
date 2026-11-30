// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Application.Workspaces;

public sealed record WorkspaceSummary(Guid Id, string Name, bool IsDemo, DateTimeOffset CreatedUtc, bool DeviceUnlockEnabled);

public enum UnlockMethod { Password, RecoveryKey, Device }

public sealed record WorkspaceCreated(WorkspaceSummary Workspace, string RecoveryKey);

public sealed record RecoveryCheckpoint(string Id, DateTimeOffset CreatedUtc, string Reason, int SchemaVersion, long SizeBytes, bool Verified);

public sealed record IntegrityReport(bool Healthy, IReadOnlyList<string> Problems, int SchemaVersion);

public sealed class WorkspaceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Thrown when credentials are wrong. The message is safe to show the user.</summary>
public sealed class UnlockFailedException(string message, Exception? inner = null) : Exception(message, inner);
