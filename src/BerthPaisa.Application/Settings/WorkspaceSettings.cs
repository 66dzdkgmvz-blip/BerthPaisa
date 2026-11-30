// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Application.Settings;

/// <summary>Workspace-level settings stored inside the encrypted database (so they travel with backups).</summary>
public sealed record WorkspaceSettings
{
    public int AutoLockMinutes { get; init; } = 10;          // 0 = never
    public bool LockOnMinimize { get; init; }
    public bool LockOnFocusLoss { get; init; }
    public string ReportingCurrency { get; init; } = "USD";
    public bool PersonalSpendingExcludesOthersShare { get; init; } = true;
    public bool ReimbursementsAsIncome { get; init; }
    public int SafeToSpendHorizonDays { get; init; } = 30;
    public decimal SafeToSpendBuffer { get; init; } = 100m;
    public decimal LowBalanceThreshold { get; init; } = 100m;
    public decimal? GoalSurplusOverride { get; init; }
    public bool PublicDataEnabled { get; init; }
    public int PublicDataStaleDays { get; init; } = 14;
    /// <summary>Off by default. When on, only ticker symbols are sent to the quote provider.</summary>
    public bool MarketPricesEnabled { get; init; }
    public int CheckpointRetention { get; init; } = 5;
    public int BackupReminderDays { get; init; } = 30;
    public string? LastBackupUtc { get; init; }
    public bool OnboardingDismissed { get; init; }
    public Dictionary<string, bool> NotificationKinds { get; init; } = new();
}

public interface ISettingsRepository
{
    Task<WorkspaceSettings> LoadAsync();
    Task SaveAsync(WorkspaceSettings settings);
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string? value);
}
